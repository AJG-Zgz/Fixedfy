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
/// US-5 (spec 004): desactiva el 2FA del PROPIO usuario. Verifica contraseña (Argon2id vía
/// <c>IPasswordHasher</c>) y segundo factor (TOTP o código de recuperación). La
/// OBLIGATORIEDAD se resuelve por BD (H-11): la membership activa <c>TenantAdmin</c> en
/// organización activa hace que <c>User.DisableTwoFactor</c> rechace con
/// <c>409 TwoFactorMandatory</c>; el flag D8 <c>EnforceForTenantAdmin</c> solo alimenta el GATE
/// de Api (BE-04) y NO este caso de uso — aquí manda la realidad de BD.
/// </summary>
/// <remarks>
/// <para>
/// Self-service (<paramref name="ActorId"/> del token). Rate-limit 5/hora por usuario.
/// Al desactivar, el dominio limpia secreto, códigos y challenges pendientes (regla §6-2).
/// </para>
/// </remarks>
public sealed record DisableTwoFactorCommand(
    Guid ActorId,
    string Password,
    string? Code = null,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<TwoFactorDeactivated>>;

/// <summary>Identificadores para el audit de <c>TwoFactorDisabled</c> (sin PII en diff, H14).</summary>
public sealed record TwoFactorDeactivated(Guid UserId, Guid? TenantId);

public sealed class DisableTwoFactorCommandValidator : AbstractValidator<DisableTwoFactorCommand>
{
    public DisableTwoFactorCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        RuleFor(x => x.Password)
            .NotEmpty()
            .MaximumLength(512);

        RuleFor(x => x.Code)
            .MaximumLength(32);
    }
}

public sealed class DisableTwoFactorCommandHandler(
    IUserRepository users,
    IRateLimiter rateLimiter,
    IPasswordHasher passwordHasher,
    IMembershipResolver membershipResolver,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options,
    ISecretProtector? secretProtector = null,
    ITotpVerifier? totpVerifier = null,
    IRecoveryCodeGenerator? recoveryCodeGenerator = null) : IRequestHandler<DisableTwoFactorCommand, Result<TwoFactorDeactivated>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<TwoFactorDeactivated>> Handle(
        DisableTwoFactorCommand request,
        CancellationToken cancellationToken)
    {
        var rateLimit = await RateLimitGate.EnforceAsync(rateLimiter,
            [new RateLimitPartition(RateLimitKeys.TwoFactorDisableUser(request.ActorId),
                _options.RateLimitTwoFactorDisableMax,
                TimeSpan.FromMinutes(_options.RateLimitTwoFactorDisableWindowMinutes))],
            cancellationToken);
        if (rateLimit is { } denied)
        {
            return Result.Failure<TwoFactorDeactivated>(denied);
        }

        var user = await users.GetByIdWithTwoFactorStateAsync(UserId.From(request.ActorId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<TwoFactorDeactivated>(AuthErrors.InvalidCredentials);
        }

        // 401 sin lockout (US-6 análogo): el lockout de 002 no aplica a este flujo.
        if (!user.PasswordHash.Verify(request.Password, passwordHasher))
        {
            return Result.Failure<TwoFactorDeactivated>(AuthErrors.InvalidCredentials);
        }

        if (!user.TwoFactorEnabled)
        {
            return Result.Failure<TwoFactorDeactivated>(AuthErrors.TwoFactorNotEnabled);
        }

        // Segundo factor obligatorio para desactivar: TOTP o código de recuperación.
        var codeValid = user.TwoFactorSecret is not null
            && PortGuards.Required(totpVerifier).Verify(
                PortGuards.Required(secretProtector).Unprotect(user.TwoFactorSecret.Value),
                request.Code ?? string.Empty,
                clock.UtcNow);

        if (!codeValid)
        {
            var recovery = user.ConsumeRecoveryCode(
                PortGuards.Required(recoveryCodeGenerator).Hash(request.Code ?? string.Empty), clock);
            if (recovery.IsFailure)
            {
                return Result.Failure<TwoFactorDeactivated>(TwoFactorErrorMapper.Map(recovery.Error));
            }
        }

        // Obligatoriedad por BD (H-11): TenantAdmin activo en organización activa no puede
        // desactivar; el dominio lo rechaza (TwoFactorMandatory ⇒ 409).
        var membership = await membershipResolver.ResolveAsync(user.Id, cancellationToken);
        var enforcement =
            membership is not null
            && membership.OrganizationIsActive
            && string.Equals(membership.Status, MembershipStatus.Active.Value, StringComparison.Ordinal)
            && string.Equals(membership.Role, Role.TenantAdmin.Value, StringComparison.Ordinal);

        var disable = user.DisableTwoFactor(enforcement, clock, membership?.OrganizationId);
        if (disable.IsFailure)
        {
            return Result.Failure<TwoFactorDeactivated>(TwoFactorErrorMapper.Map(disable.Error));
        }

        // H3: consumo de código (si lo hubo) + desactivación en UN commit.
        await users.SaveChangesAsync(cancellationToken);
        await PublishDomainEventsAsync(user, cancellationToken);

        return Result.Success(new TwoFactorDeactivated(user.Id.Value, membership?.OrganizationId));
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
