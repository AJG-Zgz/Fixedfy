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
/// US-1, paso 2 «activate» (spec 004): verifica el código TOTP contra el secreto PENDIENTE
/// (descifrado con <see cref="ISecretProtector"/>, verificado con <see cref="ITotpVerifier"/> —
/// la ventana ±1 la aplica la implementación), confirma el 2FA vía <c>User.ConfirmTwoFactor</c> y
/// emite el bloque de 10 códigos de recuperación con <see cref="IRecoveryCodeGenerator"/>:
/// la respuesta los muestra EN CLARO UNA VEZ y solo los hashes se persisten
/// (<c>User.ReplaceRecoveryCodes</c>, regla §6-2).
/// </summary>
/// <remarks>
/// <para>
/// Self-service (<paramref name="ActorId"/> del token). Rate-limit 10/15min por usuario Y por IP.
/// Errores: <c>400 TwoFactorCodeInvalid</c> / <c>409 TwoFactorNotPending</c> (incluye «ya
/// habilitado»: no hay enrolamiento pendiente que confirmar).
/// </para>
/// </remarks>
public sealed record ActivateTwoFactorCommand(
    Guid ActorId,
    string Code,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<RecoveryCodesIssued>>;

/// <summary>Bloque de códigos de recuperación en claro (mostrar UNA VEZ; solo hashes persistidos).</summary>
public sealed record RecoveryCodesIssued(IReadOnlyList<string> Codes);

public sealed class ActivateTwoFactorCommandValidator : AbstractValidator<ActivateTwoFactorCommand>
{
    public ActivateTwoFactorCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        // Forma del segundo factor: TOTP (6 dígitos) o código de recuperación (xxxxx-xxxxx);
        // la validez real la decide el dominio/infrastructure.
        RuleFor(x => x.Code)
            .NotEmpty()
            .MinimumLength(6)
            .MaximumLength(32);
    }
}

public sealed class ActivateTwoFactorCommandHandler(
    IUserRepository users,
    IRateLimiter rateLimiter,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options,
    ISecretProtector? secretProtector = null,
    ITotpVerifier? totpVerifier = null,
    IRecoveryCodeGenerator? recoveryCodeGenerator = null) : IRequestHandler<ActivateTwoFactorCommand, Result<RecoveryCodesIssued>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<RecoveryCodesIssued>> Handle(
        ActivateTwoFactorCommand request,
        CancellationToken cancellationToken)
    {
        var window = TimeSpan.FromMinutes(_options.RateLimitTwoFactorActivateWindowMinutes);
        var rateLimit = await RateLimitGate.EnforceAsync(rateLimiter,
        [
            new RateLimitPartition(RateLimitKeys.TwoFactorActivateUser(request.ActorId),
                _options.RateLimitTwoFactorActivateMax, window),
            new RateLimitPartition(RateLimitKeys.TwoFactorActivateIp(request.IpAddress),
                _options.RateLimitTwoFactorActivateMax, window)
        ], cancellationToken);
        if (rateLimit is { } denied)
        {
            return Result.Failure<RecoveryCodesIssued>(denied);
        }

        var user = await users.GetByIdAsync(UserId.From(request.ActorId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<RecoveryCodesIssued>(AuthErrors.InvalidCredentials);
        }

        // Sin enrolamiento pendiente (no iniciado, ya habilitado, o sobrescrito) ⇒ 409 uniforme.
        if (user.TwoFactorEnabled || user.TwoFactorSecret is null)
        {
            return Result.Failure<RecoveryCodesIssued>(AuthErrors.TwoFactorNotPending);
        }

        var codeValid = PortGuards.Required(totpVerifier).Verify(
            PortGuards.Required(secretProtector).Unprotect(user.TwoFactorSecret.Value),
            request.Code,
            clock.UtcNow);

        if (!codeValid)
        {
            return Result.Failure<RecoveryCodesIssued>(AuthErrors.TwoFactorCodeInvalid);
        }

        var confirm = user.ConfirmTwoFactor(clock);
        if (confirm.IsFailure)
        {
            return Result.Failure<RecoveryCodesIssued>(TwoFactorErrorMapper.Map(confirm.Error));
        }

        var block = PortGuards.Required(recoveryCodeGenerator).Generate(_options.RecoveryCodeCount);
        var replace = user.ReplaceRecoveryCodes(block.Hashes, clock);
        if (replace.IsFailure)
        {
            return Result.Failure<RecoveryCodesIssued>(TwoFactorErrorMapper.Map(replace.Error));
        }

        // H3: confirmación + bloque de códigos en UN commit del contexto compartido.
        await users.SaveChangesAsync(cancellationToken);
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
