using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// US-4 (spec 004): regenera el bloque de 10 códigos de recuperación. Exige un segundo factor
/// válido: TOTP contra el secreto vigente o un código de recuperación aún sin consumir (que se
/// consume atómicamente, S-05). El bloque anterior queda inválido
/// (<c>User.ReplaceRecoveryCodes</c>, regla §6-4); los nuevos se muestran UNA VEZ en claro.
/// </summary>
/// <remarks>
/// <para>
/// Self-service (<paramref name="ActorId"/> del token). Rate-limit 5/hora por usuario.
/// Errores: <c>409 TwoFactorNotEnabled</c> / <c>400 TwoFactorCodeInvalid</c>.
/// </para>
/// <para>
/// H-06/S-05: el consumo del código es atómico (concurrency token <c>UsedAt</c>, DB-01); si el
/// guardado pierde la carrera (<see cref="UserConcurrencyException"/>), el código ya fue
/// consumido por la operación ganadora y esta petición responde <c>400 TwoFactorCodeInvalid</c>
/// — coherente con «un solo uso» y sin sesión ni estado parcial.
/// </para>
/// </remarks>
public sealed record RegenerateRecoveryCodesCommand(
    Guid ActorId,
    string Code,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<RecoveryCodesIssued>>;

public sealed class RegenerateRecoveryCodesCommandValidator : AbstractValidator<RegenerateRecoveryCodesCommand>
{
    public RegenerateRecoveryCodesCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        RuleFor(x => x.Code)
            .NotEmpty()
            .MinimumLength(6)
            .MaximumLength(32);
    }
}

public sealed class RegenerateRecoveryCodesCommandHandler(
    IUserRepository users,
    IRateLimiter rateLimiter,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options,
    ISecretProtector? secretProtector = null,
    ITotpVerifier? totpVerifier = null,
    IRecoveryCodeGenerator? recoveryCodeGenerator = null) : IRequestHandler<RegenerateRecoveryCodesCommand, Result<RecoveryCodesIssued>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<RecoveryCodesIssued>> Handle(
        RegenerateRecoveryCodesCommand request,
        CancellationToken cancellationToken)
    {
        var rateLimit = await RateLimitGate.EnforceAsync(rateLimiter,
            [new RateLimitPartition(RateLimitKeys.TwoFactorRegenerateUser(request.ActorId),
                _options.RateLimitTwoFactorRegenerateMax,
                TimeSpan.FromMinutes(_options.RateLimitTwoFactorRegenerateWindowMinutes))],
            cancellationToken);
        if (rateLimit is { } denied)
        {
            return Result.Failure<RecoveryCodesIssued>(denied);
        }

        // Colecciones hidratadas: el consumo del código de recuperación muta las hijas.
        var user = await users.GetByIdWithTwoFactorStateAsync(UserId.From(request.ActorId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<RecoveryCodesIssued>(AuthErrors.InvalidCredentials);
        }

        if (!user.TwoFactorEnabled)
        {
            return Result.Failure<RecoveryCodesIssued>(AuthErrors.TwoFactorNotEnabled);
        }

        var codeValid = user.TwoFactorSecret is not null
            && PortGuards.Required(totpVerifier).Verify(
                PortGuards.Required(secretProtector).Unprotect(user.TwoFactorSecret.Value),
                request.Code,
                clock.UtcNow);

        if (!codeValid)
        {
            // Segundo factor alternativo: código de recuperación (consumo atómico).
            var recovery = user.ConsumeRecoveryCode(PortGuards.Required(recoveryCodeGenerator).Hash(request.Code), clock);
            if (recovery.IsFailure)
            {
                return Result.Failure<RecoveryCodesIssued>(TwoFactorErrorMapper.Map(recovery.Error));
            }
        }

        var block = PortGuards.Required(recoveryCodeGenerator).Generate(_options.RecoveryCodeCount);
        var replace = user.ReplaceRecoveryCodes(block.Hashes, clock);
        if (replace.IsFailure)
        {
            return Result.Failure<RecoveryCodesIssued>(TwoFactorErrorMapper.Map(replace.Error));
        }

        try
        {
            // H3: consumo (si lo hubo) + bloque nuevo en UN commit.
            await users.SaveChangesAsync(cancellationToken);
        }
        catch (UserConcurrencyException)
        {
            // S-05: el código (o el challenge) ya fue consumido por la operación ganadora.
            // Nada se persiste de esta petición: 400 uniforme.
            return Result.Failure<RecoveryCodesIssued>(AuthErrors.TwoFactorCodeInvalid);
        }

        await PublishDomainEventsAsync(user, cancellationToken);

        return Result.Success(new RecoveryCodesIssued(block.PlaintextCodes));
    }

    private async Task PublishDomainEventsAsync(User user, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();
    }
}
