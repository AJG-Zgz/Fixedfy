using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>Login con email/contraseña (spec 002, requirement «Login con credenciales»).</summary>
public sealed record LoginCommand(
    string Email,
    string Password,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<AuthTokens>>;

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254);

        RuleFor(x => x.Password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(512);
    }
}

public sealed class LoginCommandHandler(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IRefreshTokenStore refreshTokens,
    IRateLimiter rateLimiter,
    IJwtTokenGenerator jwtTokenGenerator,
    IMembershipResolver membershipResolver,
    IPublisher publisher,
    IDateTimeProvider clock,
    IOptions<AuthOptions> options,
    IChallengeTokenGenerator? challengeTokenGenerator = null) : IRequestHandler<LoginCommand, Result<AuthTokens>>
{
    private readonly AuthOptions _options = options.Value;

    /// <summary>H-05: emisión de sesión ÚNICA, compartida con VerifyTwoFactorCommand.</summary>
    private readonly SessionIssuer _sessions = new(jwtTokenGenerator, refreshTokens, clock);

    public async Task<Result<AuthTokens>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var partitionKey = $"ratelimit:login:{request.IpAddress ?? "unknown"}:{normalizedEmail}";

        // Fail-closed: si el almacén de contadores falla, no se procesan credenciales.
        try
        {
            // CO-001 (triage 8.3): partición ADICIONAL solo-IP. La clave original {ip}:{email}
            // permitía pulverizar 10 intentos por cada email inventado; el límite de diseño
            // (10 req/IP/15 min, design §5) se restaura con esta segunda ventana.
            var ipDecision = await rateLimiter.CheckAsync(
                $"ratelimit:login:ip:{request.IpAddress ?? "unknown"}",
                _options.RateLimitLoginMax,
                TimeSpan.FromMinutes(_options.RateLimitWindowMinutes),
                cancellationToken);

            if (!ipDecision.IsAllowed)
            {
                return Result.Failure<AuthTokens>(AuthErrors.RateLimitExceeded);
            }

            var decision = await rateLimiter.CheckAsync(
                partitionKey,
                _options.RateLimitLoginMax,
                TimeSpan.FromMinutes(_options.RateLimitWindowMinutes),
                cancellationToken);

            if (!decision.IsAllowed)
            {
                return Result.Failure<AuthTokens>(AuthErrors.RateLimitExceeded);
            }
        }
        catch (RateLimiterUnavailableException)
        {
            return Result.Failure<AuthTokens>(AuthErrors.RateLimiterUnavailable);
        }

        var user = await users.FindByEmailAsync(normalizedEmail, cancellationToken);
        if (user is null)
        {
            // CO-007 (triage 8.3): ecualización temporal. Un email inexistente ejecuta la MISMA
            // verificación Argon2id que un usuario real — contra un hash señuelo perezoso, no
            // atacable como credencial — antes del 401 idéntico. Sin ella, la latencia corta
            // delataría qué cuentas existen (enumeración de usuarios).
            passwordHasher.Verify(request.Password, DummyHash());

            await publisher.Publish(
                new LoginFailed(normalizedEmail, request.IpAddress ?? "unknown", request.UserAgent ?? "unknown", "InvalidCredentials", now),
                cancellationToken);

            return Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);
        }

        user.UnlockIfExpired(clock);

        if (!user.IsActive)
        {
            // BE-A-01 (AUD-01): ecualización temporal para la rama de cuenta INACTIVA — ejecuta
            // la MISMA verificación Argon2id que las ramas 401 existentes (email inexistente,
            // contraseña errónea) ANTES del 401 idéntico, para que la latencia corta no delatee
            // qué cuentas están desactivadas (enumeración parcial del estado). El resultado se
            // descarta: la respuesta es siempre InvalidCredentials.
            passwordHasher.Verify(request.Password, DummyHash());

            return Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);
        }

        // Spec 003 (D4/F-02/H7): el tenant se resuelve EXCLUSIVAMENTE de la membership activa en
        // BD (ruta de plataforma H1, sin contexto de tenant). NUNCA hay fallback a User.TenantId:
        // si no hay membership usable (Active, o Invited para el primer cambio de contraseña), el
        // login termina en 403 NoActiveMembership. La resolución precede a la verificación de
        // contraseña para que los eventos de dominio (UserLoggedIn/AccountLocked, H7) y la
        // auditoría (S02) lleven el tenant de la membership; el resultado solo se consume tras
        // verificar credenciales (no filtra estado de membership ante contraseña errónea).
        var membership = await membershipResolver.ResolveAsync(user.Id, cancellationToken);

        if (user.IsLockedOut(clock))
        {
            return Result.Failure<AuthTokens>(AuthErrors.AccountLocked);
        }

        if (!user.PasswordHash.Verify(request.Password, passwordHasher))
        {
            user.RecordLoginFailure(
                _options.LockoutMaxAttempts,
                TimeSpan.FromMinutes(_options.LockoutWindowMinutes),
                clock,
                membership?.OrganizationId);

            await users.SaveChangesAsync(cancellationToken);
            await PublishDomainEventsAsync(user, cancellationToken);

            return user.IsLockedOut(clock)
                ? Result.Failure<AuthTokens>(AuthErrors.AccountLocked)
                : Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);
        }

        if (membership is null || membership.OrganizationId == Guid.Empty)
        {
            return Result.Failure<AuthTokens>(AuthErrors.NoActiveMembership);
        }

        var tenantId = membership.OrganizationId;

        // ------------------------------------------------------------------ Spec 004 (US-2/H-05): rama 2FA
        //
        // Con 2FA habilitado el login NO emite tokens: emite un challenge opaco de un solo
        // propósito (≥128 bits vía puerto BE-03; en BD SOLO su hash SHA-256, helper local
        // ChallengeTokenHasher) en la MISMA transacción (H3) y responde
        // {two-factor-required: true, two-factor-token, expires-in}. La sesión real se emite en
        // VerifyTwoFactorCommand con el mismo SessionIssuer (H-05). La auditoría del pipeline
        // registra TwoFactorChallengeIssued — NUNCA LoginFailed ni LoginSuccess (H-05).
        if (user.TwoFactorEnabled)
        {
            // Colecciones hidratadas: IssueTwoFactorChallenge limpia el challenge anterior
            // (regla §6-1: máximo UNO activo; delete-orphan en DB-01 elimina la fila previa).
            user = await users.GetByIdWithTwoFactorStateAsync(user.Id, cancellationToken) ?? user;

            // Puerto transicional (BE-02→BE-03): guard explícito, nunca un NRE silencioso.
            var generator = PortGuards.Required(challengeTokenGenerator);
            var challengeToken = generator.CreateToken();
            var ttl = TimeSpan.FromSeconds(_options.TwoFactorChallengeTtlSeconds);

            var issue = user.IssueTwoFactorChallenge(
                ChallengeTokenHasher.Hash(challengeToken), ttl, clock, tenantId);
            if (issue.IsFailure)
            {
                return Result.Failure<AuthTokens>(issue.Error);
            }

            await users.SaveChangesAsync(cancellationToken);
            await PublishDomainEventsAsync(user, cancellationToken);

            return Result.Success(new AuthTokens(
                user.Id.Value,
                tenantId,
                AccessToken: string.Empty,
                AccessTokenExpiresAt: now,
                RefreshToken: string.Empty,
                RefreshTokenExpiresAt: now,
                membership.PasswordChangeRequired,
                TwoFactorRequired: true,
                TwoFactorToken: challengeToken,
                ChallengeExpiresIn: (int)ttl.TotalSeconds));
        }

        var login = user.RecordLoginSuccess(clock, tenantId);
        if (login.IsFailure)
        {
            return Result.Failure<AuthTokens>(login.Error);
        }

        // H8: el slug del claim tenant_slug se resuelve de la membership en BD EN LA EMISIÓN
        // (snapshot del resolver); el guard X-Tenant-Slug contrasta claim-vs-cabecera sin lookup.
        var tokens = await _sessions.IssueAsync(
            user, membership, request.IpAddress, request.UserAgent,
            TimeSpan.FromDays(_options.RefreshTokenDays), cancellationToken);

        await users.SaveChangesAsync(cancellationToken);
        await PublishDomainEventsAsync(user, cancellationToken);

        return Result.Success(tokens);
    }

    private async Task PublishDomainEventsAsync(User user, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();
    }

    /// <summary>
    /// Hash señuelo para la ecualización temporal del login (CO-007 email inexistente + BE-A-01
    /// cuenta inactiva). Perezoso: solo se deriva la primera vez que una rama 401 lo necesita en
    /// esta instancia; el secreto es aleatorio por derivación, así que la cadena resultante no
    /// es la credencial de ninguna cuenta.
    /// </summary>
    private string DummyHash() => _dummyHash ??= passwordHasher.Hash(
        "fixedfy-dummy:" + Guid.NewGuid().ToString("N"));

    private string? _dummyHash;
}
