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
/// US-7 (spec 004): supresión de la cuenta del PROPIO actor (RGPD — olvido, D3). En UNA única
/// transacción (H3 — excepción documentada: cruza las raíces <c>User</c> y <c>Organization</c>):
/// revoca todos los refresh tokens, anonimiza el <c>User</c> en sitio (email → placeholder
/// <c>deleted-{userId:N}@anonymized.invalid</c>, hash señuelo inservible tipo DummyHash, secreto
/// TOTP y códigos eliminados, <c>IsActive=false</c>) y desactiva TODAS sus memberships VÍA LAS
/// RAÍCES <c>Organization</c> (H-07/H-08). La auditoría conserva el GUID del actor (no es PII).
/// </summary>
/// <remarks>
/// <para>
/// <b>Invariante de último admin (H-17)</b>: se consulta por BD sobre TODAS las organizaciones
/// del usuario (via <see cref="IRetentionCandidateStore"/>) y se responde
/// <c>422 LastActiveAdmin</c> ANTES de mutar nada. La raíz <c>Organization</c> lo re-valida en
/// <c>SetStatus</c> (belt-and-suspenders ante carreras).
/// </para>
/// <para>
/// Self-service (<paramref name="ActorId"/> del token). Rate-limit 3/hora por usuario. Funciona
/// también con el usuario YA INACTIVO (self-service tras desactivación por Admin). Gate de
/// contraseña: con <c>PasswordChangeRequired=true</c> lo bloquea Api (D7) — el comando no lo duplica.
/// </para>
/// <para>
/// Segundo factor: si el 2FA está habilitado, exige TOTP o código de recuperación válido
/// (<paramref name="Code"/>), igual que <c>DisableTwoFactor</c>.
/// </para>
/// </remarks>
public sealed record DeleteMyAccountCommand(
    Guid ActorId,
    string Password,
    string? Code = null,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<DeletedAccount>>;

/// <summary>Identificadores para el audit de <c>AccountDeleted</c> (actor GUID, sin PII en diff).</summary>
public sealed record DeletedAccount(Guid UserId, Guid? TenantId);

public sealed class DeleteMyAccountCommandValidator : AbstractValidator<DeleteMyAccountCommand>
{
    public DeleteMyAccountCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        RuleFor(x => x.Password)
            .NotEmpty()
            .MaximumLength(512);

        RuleFor(x => x.Code)
            .MaximumLength(32);
    }
}

public sealed class DeleteMyAccountCommandHandler(
    IUserRepository users,
    IRateLimiter rateLimiter,
    IPasswordHasher passwordHasher,
    IRetentionCandidateStore? retentionStore = null,
    IRefreshTokenStore? refreshTokens = null,
    IDateTimeProvider clock = null!,
    IPublisher? publisher = null,
    IOptions<AuthOptions>? options = null,
    ISecretProtector? secretProtector = null,
    ITotpVerifier? totpVerifier = null,
    IRecoveryCodeGenerator? recoveryCodeGenerator = null) : IRequestHandler<DeleteMyAccountCommand, Result<DeletedAccount>>
{
    private readonly AuthOptions _options = options!.Value;

    public async Task<Result<DeletedAccount>> Handle(
        DeleteMyAccountCommand request,
        CancellationToken cancellationToken)
    {
        var rateLimit = await RateLimitGate.EnforceAsync(rateLimiter,
            [new RateLimitPartition(RateLimitKeys.DeleteAccountUser(request.ActorId),
                _options.RateLimitDeleteAccountMax,
                TimeSpan.FromMinutes(_options.RateLimitDeleteAccountWindowMinutes))],
            cancellationToken);
        if (rateLimit is { } denied)
        {
            return Result.Failure<DeletedAccount>(denied);
        }

        var user = await users.GetByIdWithTwoFactorStateAsync(UserId.From(request.ActorId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<DeletedAccount>(AuthErrors.InvalidCredentials);
        }

        // 401 uniforme (US-7): contraseña incorrecta, sin lockout (patrón de change-password).
        if (!user.PasswordHash.Verify(request.Password, passwordHasher))
        {
            return Result.Failure<DeletedAccount>(AuthErrors.InvalidCredentials);
        }

        if (user.TwoFactorEnabled)
        {
            var codeValid =
                user.TwoFactorSecret is not null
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
                    return Result.Failure<DeletedAccount>(TwoFactorErrorMapper.Map(recovery.Error));
                }
            }
        }

        // Descubrimiento de TODAS las organizaciones del usuario (sin filtro de tenant: la ruta
        // autorizada del puerto; el titular opera sobre sus propios datos).
        var states = await PortGuards.Required(retentionStore)
            .GetMembershipStatesAsync(user.Id.Value, cancellationToken);
        var organizationIds = states
            .Select(state => state.OrganizationId)
            .Distinct()
            .ToList();

        var organizations = new List<Organization>(organizationIds.Count);
        foreach (var organizationId in organizationIds)
        {
            var organization = await PortGuards.Required(retentionStore).GetOrganizationForSystemMutationsAsync(
                OrganizationId.From(organizationId), cancellationToken);
            if (organization is null)
            {
                // Incoherencia estado-port: no se puede desactivar de forma fiable ⇒ fallo
                // explícito antes de mutar (nada se persiste).
                return Result.Failure<DeletedAccount>(AuthErrors.NoActiveMembership);
            }

            organizations.Add(organization);
        }

        // H-17: invariante de último admin ANTES de mutar NADA (422 LastActiveAdmin).
        var lastAdminConflict = FindLastActiveAdminConflict(organizations, user.Id);
        if (lastAdminConflict is { } adminConflict)
        {
            return Result.Failure<DeletedAccount>(adminConflict);
        }

        // H-07/H-08: desactivar TODAS las memberships VÍA LAS RAÍCES (solo las Active: las ya
        // Deactivated son no-ops). La raíz evalúa el invariante de último admin por si una
        // carrera escapa al pre-chequeo; el error de la raíz viaja tal cual (mismo código 422).
        Guid? lastTenantId = null;
        foreach (var organization in organizations)
        {
            foreach (var membership in organization.Memberships)
            {
                if (membership.UserId != user.Id)
                {
                    continue;
                }

                lastTenantId = organization.Id.Value;

                if (!string.Equals(membership.Status.Value, MembershipStatus.Active.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                var deactivate = organization.SetStatus(membership.Id, MembershipStatus.Deactivated, clock);
                if (deactivate.IsFailure)
                {
                    // Organization.LastActiveAdmin ⇒ 422; nada se ha persistido aún (H3).
                    return Result.Failure<DeletedAccount>(deactivate.Error);
                }
            }
        }

        // Anonimización en sitio: placeholder canónico (política de Application; el VO Email lo
        // valida) + hash señuelo inservible (mismo patrón que DummyHash del login).
        var placeholder = $"deleted-{user.Id.Value:N}@anonymized.invalid";
        var unusableHash = passwordHasher.Hash("fixedfy-anonymized:" + Guid.NewGuid().ToString("N"));

        var anonymize = user.Anonymize(
            placeholder,
            PasswordHash.CreateFromHash(unusableHash),
            clock,
            tenantId: lastTenantId);
        if (anonymize.IsFailure)
        {
            return Result.Failure<DeletedAccount>(anonymize.Error);
        }

        // Revocación de TODAS las sesiones (patrón de desactivación de 003 / change-password).
        await PortGuards.Required(refreshTokens).RevokeAllForUserAsync(user.Id, "AccountDeleted", cancellationToken);

        // Boundary transaccional H3: user + organizaciones + revocaciones en UN commit del
        // contexto compartido. Un fallo posterior no deja estado parcial.
        await users.SaveChangesAsync(cancellationToken);

        await PublishDomainEventsAsync(user, organizations, cancellationToken);

        return Result.Success(new DeletedAccount(user.Id.Value, lastTenantId));
    }

    /// <summary>
    /// H-17: ¿el usuario es el ÚLTIMO TenantAdmin ACTIVO de alguna organización ACTIVA? Consulta
    /// sobre los agregados cargados (todas las memberships, sin filtro de tenant). Devuelve el
    /// error canónico (mismo código que la raíz: <c>Organization.LastActiveAdmin</c> ⇒ 422).
    /// </summary>
    private static Error? FindLastActiveAdminConflict(IReadOnlyList<Organization> organizations, UserId userId)
    {
        foreach (var organization in organizations)
        {
            if (!organization.IsActive)
            {
                continue;
            }

            var ownMembership = organization.Memberships.FirstOrDefault(membership => membership.UserId == userId);
            if (ownMembership is null
                || !string.Equals(ownMembership.Status.Value, MembershipStatus.Active.Value, StringComparison.Ordinal)
                || !ownMembership.Role.IsTenantAdmin)
            {
                continue;
            }

            var hasOtherActiveAdmin = organization.Memberships.Any(membership =>
                membership.UserId != userId
                && string.Equals(membership.Status.Value, MembershipStatus.Active.Value, StringComparison.Ordinal)
                && membership.Role.IsTenantAdmin);

            if (!hasOtherActiveAdmin)
            {
                return TenancyErrors.LastActiveAdmin;
            }
        }

        return null;
    }

    private async Task PublishDomainEventsAsync(
        User user,
        IReadOnlyList<Organization> organizations,
        CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await PortGuards.Required(publisher).Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();

        foreach (var organization in organizations)
        {
            foreach (var domainEvent in organization.DomainEvents.ToArray())
            {
                await PortGuards.Required(publisher).Publish(domainEvent, cancellationToken);
            }

            organization.ClearDomainEvents();
        }
    }
}
