using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// US-2 (spec 004): segundo paso del login con 2FA. El token de challenge ES la credencial
/// (el comando es AllowAnonymous-friendly: el endpoint de Api declara AllowAnonymous explícito,
/// H-12); el <paramref name="TwoFactorToken"/> llega en claro y se trabaja SOLO con su hash
/// SHA-256 (<c>ChallengeTokenHasher</c>). Verifica TOTP (ventana ±1 en la implementación) o un
/// código de recuperación con consumo atómico (S-05). El éxito emite la sesión normal de 002 con
/// el MISMO <see cref="SessionIssuer"/> del login (H-05: cuerpo idéntico al login sin 2FA).
/// </summary>
/// <remarks>
/// <para>
/// <b>Rate-limits (S-08/H-06)</b>: con challenge válido se consume la partición usuario+IP
/// (10/15min); con challenge inválido (sin usuario identificado) la partición IP+hash del token
/// (sin oráculo) — en ambos casos se evalúa SIEMPRE el techo grueso solo-IP (~100/min).
/// </para>
/// <para>
/// <b>401 uniforme</b>: token desconocido, ajeno, ya consumido o expirado, y también 2FA
/// desactivada o enrolamiento sobrescrito entre login y verify (S-11: re-validación por BD de
/// <c>TwoFactorEnabled</c> y de la pertenencia del challenge al enrolamiento activo) responden
/// el MISMO <c>TwoFactorTokenInvalid</c>.
/// </para>
/// <para>
/// <b>Fallos y concurrencia</b>: cada código incorrecto registra un fallo del challenge
/// (<c>FailedCount</c> concurrency token, DB-01); ante carrera perdida (H-06) se re-lee y
/// reintenta UNA vez — el fallo nunca se pierde. El 5.º fallo inutiliza el challenge
/// (<c>403 TwoFactorLocked</c>). En el camino de ÉXITO, la pérdida de la carrera (S-05: el
/// verify paralelo ganador ya consumió el challenge/código) responde el 401 uniforme y JAMÁS
/// emite segunda sesión.
/// </para>
/// </remarks>
public sealed record VerifyTwoFactorCommand(
    string TwoFactorToken,
    string Code,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<AuthTokens>>;

public sealed class VerifyTwoFactorCommandValidator : AbstractValidator<VerifyTwoFactorCommand>
{
    public VerifyTwoFactorCommandValidator()
    {
        // El token opaco es 32 bytes base64url (43-44 chars); forma laxa aquí, la validez real
        // es el lookup por hash en BD (401 uniforme).
        RuleFor(x => x.TwoFactorToken)
            .NotEmpty()
            .MaximumLength(256);

        RuleFor(x => x.Code)
            .NotEmpty()
            .MinimumLength(6)
            .MaximumLength(32);
    }
}

public sealed class VerifyTwoFactorCommandHandler : IRequestHandler<VerifyTwoFactorCommand, Result<AuthTokens>>
{
    private readonly AuthOptions _options;
    private readonly SessionIssuer _sessions;
    private readonly IUserRepository _users;
    private readonly IMembershipResolver _membershipResolver;
    private readonly ISecretProtector? _secretProtector;
    private readonly ITotpVerifier? _totpVerifier;
    private readonly IRecoveryCodeGenerator? _recoveryCodeGenerator;
    private readonly IRateLimiter _rateLimiter;
    private readonly IDateTimeProvider _clock;
    private readonly IPublisher _publisher;

    public VerifyTwoFactorCommandHandler(
        IUserRepository users,
        IRefreshTokenStore refreshTokens,
        IJwtTokenGenerator jwtTokenGenerator,
        IMembershipResolver membershipResolver,
        IRateLimiter rateLimiter,
        IDateTimeProvider clock,
        IPublisher publisher,
        IOptions<AuthOptions> options,
        ISecretProtector? secretProtector = null,
        ITotpVerifier? totpVerifier = null,
        IRecoveryCodeGenerator? recoveryCodeGenerator = null)
    {
        _users = users;
        _membershipResolver = membershipResolver;
        _secretProtector = secretProtector;
        _totpVerifier = totpVerifier;
        _recoveryCodeGenerator = recoveryCodeGenerator;
        _rateLimiter = rateLimiter;
        _clock = clock;
        _publisher = publisher;
        _options = options.Value;

        // H-05: emisión de sesión ÚNICA, compartida con LoginCommand.
        _sessions = new SessionIssuer(jwtTokenGenerator, refreshTokens, clock);
    }

    public async Task<Result<AuthTokens>> Handle(
        VerifyTwoFactorCommand request,
        CancellationToken cancellationToken)
    {
        var tokenHash = ChallengeTokenHasher.Hash(request.TwoFactorToken);

        // S-08: techo grueso SOLO por IP — se evalúa SIEMPRE (challenge válido o no), primero.
        var ipCeiling = await RateLimitGate.EnforceAsync(_rateLimiter,
            [new RateLimitPartition(RateLimitKeys.TwoFactorVerifyIpCeiling(request.IpAddress),
                _options.RateLimitVerifyIpCeilingPerMinute,
                TimeSpan.FromMinutes(1))],
            cancellationToken);
        if (ipCeiling is { } ipCeilingDenied)
        {
            return Result.Failure<AuthTokens>(ipCeilingDenied);
        }

        var user = await _users.FindByChallengeTokenHashAsync(tokenHash, cancellationToken);
        var challenge = user?.ActiveTwoFactorChallenge;

        // 401 UNIFORME (sin oráculo): token desconocido/ajeno/consumido/expirado; y S-11: 2FA
        // desactivada o enrolamiento sobrescrito entre login y verify (re-validación por BD).
        // BE-A-05 (AUD-01): la doble comprobación del hash es en TIEMPO CONSTANTE sobre los
        // bytes decodificados (S-06), no un string.Equals ordinal — una diferencia de longitud
        // responde false inmediato y el hex no válido es fail-closed.
        var challengeValid =
            user is not null
            && challenge is not null
            && ChallengeHashMatches(challenge.TokenHash, tokenHash)
            && user.TwoFactorEnabled
            && !challenge.IsExpired(_clock);

        if (!challengeValid)
        {
            // Partición IP+hash del token (H-06): consume cuota; sin detalle sobre la causa.
            var invalidPartition = await RateLimitGate.EnforceAsync(_rateLimiter,
                [new RateLimitPartition(RateLimitKeys.TwoFactorVerifyInvalidToken(request.IpAddress, tokenHash),
                    _options.RateLimitTwoFactorVerifyMax,
                    TimeSpan.FromMinutes(_options.RateLimitTwoFactorVerifyWindowMinutes))],
                cancellationToken);
            if (invalidPartition is { } invalidDenied)
            {
                return Result.Failure<AuthTokens>(invalidDenied);
            }

            return Result.Failure<AuthTokens>(AuthErrors.TwoFactorTokenInvalid);
        }

        // Challenge válido: partición usuario+IP (10/15min).
        var verifyWindow = TimeSpan.FromMinutes(_options.RateLimitTwoFactorVerifyWindowMinutes);
        var validPartition = await RateLimitGate.EnforceAsync(_rateLimiter,
        [
            new RateLimitPartition(RateLimitKeys.TwoFactorVerifyUser(user!.Id.Value),
                _options.RateLimitTwoFactorVerifyMax, verifyWindow),
            new RateLimitPartition(RateLimitKeys.TwoFactorVerifyIp(request.IpAddress),
                _options.RateLimitTwoFactorVerifyMax, verifyWindow)
        ], cancellationToken);
        if (validPartition is { } validDenied)
        {
            return Result.Failure<AuthTokens>(validDenied);
        }

        // Primer factor: TOTP contra el secreto vigente (descifrado; ventana ±1 en BE-03).
        var codeValid =
            user.TwoFactorSecret is not null
            && PortGuards.Required(_totpVerifier).Verify(
                PortGuards.Required(_secretProtector).Unprotect(user.TwoFactorSecret.Value),
                request.Code,
                _clock.UtcNow);

        if (!codeValid)
        {
            // Segundo factor alternativo: código de recuperación con consumo atómico (S-05).
            var recovery = user.ConsumeRecoveryCode(PortGuards.Required(_recoveryCodeGenerator).Hash(request.Code), _clock);
            if (recovery.IsFailure)
            {
                // Registrar el fallo del challenge y responder (400 o 403 si quedó bloqueado).
                return await RecordFailureAndRespondAsync(user, tokenHash, cancellationToken);
            }
        }

        // La sesión se emite bajo la membership VIGENTE en BD (re-resolución, H8/F-02).
        var membership = await _membershipResolver.ResolveAsync(user.Id, cancellationToken);
        if (membership is null || membership.OrganizationId == Guid.Empty)
        {
            return Result.Failure<AuthTokens>(AuthErrors.NoActiveMembership);
        }

        var login = user.RecordLoginSuccess(_clock, membership.OrganizationId);
        if (login.IsFailure)
        {
            return Result.Failure<AuthTokens>(login.Error);
        }

        var consume = user.ConsumeTwoFactorChallenge(_clock);
        if (consume.IsFailure)
        {
            return Result.Failure<AuthTokens>(TwoFactorErrorMapper.Map(consume.Error));
        }

        // Sesión idéntica a la del login sin 2FA (SessionIssuer encola el INSERT del refresh).
        var tokens = await _sessions.IssueAsync(
            user, membership, request.IpAddress, request.UserAgent,
            TimeSpan.FromDays(_options.RefreshTokenDays), cancellationToken);

        // H3/S-05: consumo del challenge (+UsedAt si recovery) + INSERT del refresh en UN commit.
        try
        {
            await _users.SaveChangesAsync(cancellationToken);
        }
        catch (UserConcurrencyException)
        {
            // S-05/H-06: el verify paralelo ganador ya consumió el challenge/código. El perdedor
            // no emite sesión (exactamente UNA sesión por challenge/código) y responde el 401
            // uniforme (el token ya no es válido).
            return Result.Failure<AuthTokens>(AuthErrors.TwoFactorTokenInvalid);
        }

        await PublishDomainEventsAsync(user, cancellationToken);

        return Result.Success(tokens);
    }

    /// <summary>
    /// Registra el fallo del challenge y responde. H-06: <c>FailedCount</c> es concurrency token;
    /// si el guardado pierde la carrera se RE-LEE el challenge vigente y se reintenta UNA vez —
    /// el fallo nunca se pierde por concurrencia. La membership no se consulta para el evento
    /// (Guid.Empty = marcador «sin tenant», mismo patrón que <c>RecordLoginSuccess</c> default).
    /// </summary>
    /// <summary>
    /// BE-A-05 (AUD-01, S-06): comparación del hash del challenge en TIEMPO CONSTANTE. Ambos
    /// lados son SHA-256 hex (minúscula, <see cref="ChallengeTokenHasher.Hash"/>), así que se
    /// decodifican a bytes y se comparan con
    /// <see cref="System.Security.Cryptography.CryptographicOperations.FixedTimeEquals"/>;
    /// longitudes distintas devuelven false inmediato (no hay material secreto que filtre por
    /// longitud: ambos lados son siempre 64 chars si son válidos) y un hash almacenado corrupto
    /// (hex no decodificable) es fail-closed: challenge no válido, 401 uniforme sin oráculo.
    /// </summary>
    private static bool ChallengeHashMatches(string storedHash, string tokenHash)
    {
        byte[] storedBytes;
        byte[] tokenBytes;
        try
        {
            storedBytes = Convert.FromHexString(storedHash);
            tokenBytes = Convert.FromHexString(tokenHash);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }

        return storedBytes.Length == tokenBytes.Length
               && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(storedBytes, tokenBytes);
    }

    private async Task<Result<AuthTokens>> RecordFailureAndRespondAsync(
        User user,
        string tokenHash,
        CancellationToken cancellationToken)
    {
        var record = user.RecordTwoFactorChallengeFailure(_clock);
        if (record.IsFailure)
        {
            return Result.Failure<AuthTokens>(TwoFactorErrorMapper.Map(record.Error));
        }

        try
        {
            await _users.SaveChangesAsync(cancellationToken);
        }
        catch (UserConcurrencyException)
        {
            // Re-lectura del challenge VIGENTE y un reintento acotado.
            var current = await _users.FindByChallengeTokenHashAsync(tokenHash, cancellationToken);
            if (current is not null
                && current.ActiveTwoFactorChallenge is { } retryChallenge
                && ChallengeHashMatches(retryChallenge.TokenHash, tokenHash)
                && !retryChallenge.IsLocked)
            {
                current.RecordTwoFactorChallengeFailure(_clock);
                try
                {
                    await _users.SaveChangesAsync(cancellationToken);
                }
                catch (UserConcurrencyException)
                {
                    // El ganador de la segunda carrera ya persistió su incremento: el estado
                    // re-leído lo refleja; el fallo de ESTA petición no se pierde.
                }

                user = current;
            }
            else if (current is not null)
            {
                user = current;
            }
        }

        await PublishDomainEventsAsync(user, cancellationToken);

        return user.ActiveTwoFactorChallenge is { IsLocked: true }
            ? Result.Failure<AuthTokens>(AuthErrors.TwoFactorLocked)
            : Result.Failure<AuthTokens>(AuthErrors.TwoFactorCodeInvalid);
    }

    private async Task PublishDomainEventsAsync(User user, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await _publisher.Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();
    }
}
