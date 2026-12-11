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
/// Cambio de contraseña propia (spec 003, US-6): completa el primer cambio obligatorio — limpia
/// <c>PasswordChangeRequired</c>, pasa la membership <c>Invited</c> a <c>Active</c> vía la raíz
/// <c>Organization.CompleteFirstPasswordChange</c> — y revoca los refresh tokens del usuario
/// (F-07: rate-limit doble 5/min por usuario Y por IP). La regla de negocio vive en Domain.
/// </summary>
/// <remarks>
/// <para>
/// El <paramref name="UserId"/> viene SIEMPRE del access token validado (patrón
/// <c>LogoutCommand</c>), nunca del cuerpo. La membership se resuelve por UserId SIN contexto de
/// tenant — el mismo camino de plataforma pre-autenticación del resolver (H1: el filtro global
/// con contexto nulo devolvería 0 filas).
/// </para>
/// <para>
/// Revocación de tokens: la petición no viaja con el refresh token (solo access token), de modo
/// que "los demás refresh tokens" se materializa revocando TODOS los del usuario vía
/// <see cref="IRefreshTokenStore.RevokeAllForUserAsync"/> — tras el cambio, toda sesión debe
/// re-autenticarse con la nueva contraseña (decisión documentada; el design D2 lo exige para
/// cerrar el secuestro posterior de la contraseña temporal).
/// </para>
/// <para>
/// El lockout de 002 NO aplica aquí (US-6: "sin bloquear por intentos el flujo"): solo
/// rate-limit. La contraseña actual incorrecta ⇒ <c>401 InvalidCredentials</c> sin incrementar
/// el contador de fallos del login.
/// </para>
/// </remarks>
public sealed record ChangeOwnPasswordCommand(
    Guid UserId,
    string CurrentPassword,
    string NewPassword,
    string? IpAddress = null) : ICommand<Result<PasswordChanged>>;

/// <summary>Identificadores para el audit de <c>FirstPasswordChanged</c> (sin PII en diff, H14).</summary>
public sealed record PasswordChanged(
    Guid UserId,
    Guid TenantId,
    Guid MembershipId);

public sealed class ChangeOwnPasswordCommandValidator : AbstractValidator<ChangeOwnPasswordCommand>
{
    public ChangeOwnPasswordCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();

        RuleFor(x => x.CurrentPassword)
            .NotEmpty()
            .MaximumLength(Password.MaximumLength);

        // La política la valida el VO Password (D6); aquí solo forma.
        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .MaximumLength(Password.MaximumLength);
    }
}

public sealed class ChangeOwnPasswordCommandHandler(
    IUserRepository users,
    IOrganizationRepository organizations,
    IMembershipResolver membershipResolver,
    IPasswordHasher passwordHasher,
    IRefreshTokenStore refreshTokens,
    IRateLimiter rateLimiter,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options) : IRequestHandler<ChangeOwnPasswordCommand, Result<PasswordChanged>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<PasswordChanged>> Handle(
        ChangeOwnPasswordCommand request,
        CancellationToken cancellationToken)
    {
        // F-07: doble partición (usuario E IP), fail-closed si el almacén de contadores falla.
        try
        {
            var userDecision = await rateLimiter.CheckAsync(
                $"ratelimit:change-password:user:{request.UserId}",
                _options.RateLimitChangePasswordMax,
                TimeSpan.FromMinutes(_options.RateLimitChangePasswordWindowMinutes),
                cancellationToken);

            if (!userDecision.IsAllowed)
            {
                return Result.Failure<PasswordChanged>(TenancyErrors.RateLimitExceeded);
            }

            var ipDecision = await rateLimiter.CheckAsync(
                $"ratelimit:change-password:ip:{request.IpAddress ?? "unknown"}",
                _options.RateLimitChangePasswordMax,
                TimeSpan.FromMinutes(_options.RateLimitChangePasswordWindowMinutes),
                cancellationToken);

            if (!ipDecision.IsAllowed)
            {
                return Result.Failure<PasswordChanged>(TenancyErrors.RateLimitExceeded);
            }
        }
        catch (RateLimiterUnavailableException)
        {
            return Result.Failure<PasswordChanged>(TenancyErrors.RateLimiterUnavailable);
        }

        var user = await users.GetByIdAsync(UserId.From(request.UserId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<PasswordChanged>(AuthErrors.InvalidCredentials);
        }

        // 401 sin lockout: el lockout de 002 no aplica a este flujo (US-6).
        if (!user.PasswordHash.Verify(request.CurrentPassword, passwordHasher))
        {
            return Result.Failure<PasswordChanged>(AuthErrors.InvalidCredentials);
        }

        // Política de la nueva contraseña en DOMAIN (D6) — errores 400 (WeakPassword).
        var passwordResult = Password.Create(request.NewPassword);
        if (passwordResult.IsFailure)
        {
            return Result.Failure<PasswordChanged>(passwordResult.Error);
        }

        // Ruta de plataforma (H1): membership por UserId SIN contexto de tenant.
        var membershipSnapshot = await membershipResolver.ResolveAsync(user.Id, cancellationToken);
        if (membershipSnapshot is null)
        {
            return Result.Failure<PasswordChanged>(AuthErrors.NoActiveMembership);
        }

        // La regla vive en la raíz (hijas solo vía raíz): limpia PasswordChangeRequired y activa
        // la membership si estaba Invited, emitiendo FirstPasswordChanged.
        var organization = await organizations.GetByIdIncludingMembershipsAsync(
            OrganizationId.From(membershipSnapshot.OrganizationId),
            cancellationToken);
        if (organization is null)
        {
            return Result.Failure<PasswordChanged>(AuthErrors.NoActiveMembership);
        }

        var membership = organization.Memberships.FirstOrDefault(member =>
            member.UserId == user.Id && member.Id.Value == membershipSnapshot.MembershipId);
        if (membership is null)
        {
            return Result.Failure<PasswordChanged>(AuthErrors.NoActiveMembership);
        }

        var changeResult = organization.CompleteFirstPasswordChange(membership.Id, clock);
        if (changeResult.IsFailure)
        {
            // Membership.PasswordChangeNotRequired: el endpoint solo completa el primer cambio
            // obligatorio (límite del dominio actual, T1); sin flag no hay nada que completar.
            return Result.Failure<PasswordChanged>(changeResult.Error);
        }

        var hashResult = user.ChangePassword(
            PasswordHash.CreateFromHash(passwordHasher.Hash(passwordResult.Value.Value)));
        if (hashResult.IsFailure)
        {
            return Result.Failure<PasswordChanged>(hashResult.Error);
        }

        // Revoca TODOS los refresh tokens del usuario (ver remarks): ninguna sesión sobrevive al
        // cambio; el reuso de un token revocado derivaría en cascada TokenReused (002).
        await refreshTokens.RevokeAllForUserAsync(user.Id, "FirstPasswordChange", cancellationToken);

        // Boundary transaccional único (H3): hash + membership + revocaciones en UN commit del
        // contexto compartido (todos los repos vacían el mismo DbContext scoped).
        await organizations.SaveChangesAsync(cancellationToken);

        await PublishDomainEventsAsync(organization, cancellationToken);

        return Result.Success(new PasswordChanged(
            user.Id.Value,
            membershipSnapshot.OrganizationId,
            membership.Id.Value));
    }

    private async Task PublishDomainEventsAsync(Organization organization, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in organization.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        organization.ClearDomainEvents();
    }
}
