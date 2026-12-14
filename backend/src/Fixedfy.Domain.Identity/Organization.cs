using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

/// <summary>
/// Raíz del agregado de tenancy (spec 003, §3). Agrupa las <see cref="Membership"/> (entidades
/// hijas: solo se manipulan por métodos de esta raíz) y guarda el invariante crítico de
/// <b>último admin activo</b>: ninguna operación puede dejar a la organización sin ninguna
/// membership <c>Active</c> con rol <c>TenantAdmin</c>. El invariante se evalúa sobre la
/// <b>combinación resultante</b> de la operación (rol + estado post-operación, H11), nunca campo
/// a campo, para soportar el PATCH atómico de `status` y `role` del contrato (§5).
/// </summary>
public sealed class Organization : AggregateRoot<OrganizationId>
{
    public const int NameMinLength = 1;
    public const int NameMaxLength = 120;

    private readonly List<Membership> _memberships = [];

    public string Name { get; private set; } = null!;
    public Slug Slug { get; private set; } = null!;

    /// <summary>
    /// Invariante de último admin exigido solo con la organización activa (§3); el
    /// aprovisionamiento siempre la crea activa y no existe (aún) camino para desactivarla.
    /// </summary>
    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Exposición de solo lectura: la mutación de miembros es siempre vía la raíz.</summary>
    public IReadOnlyList<Membership> Memberships => _memberships.AsReadOnly();

    private Organization() { } // EF Core

    private Organization(OrganizationId id, string name, Slug slug, IDateTimeProvider clock)
        : base(id)
    {
        Name = name;
        Slug = slug;
        IsActive = true;
        CreatedAt = clock.UtcNow;
    }

    /// <summary>
    /// Aprovisionamiento self-service (US-1, D1): crea la organización activa y, si hay
    /// fundador, su membership <c>Active</c> con rol <c>TenantAdmin</c> (sin cambio de
    /// contraseña obligatorio: la contraseña la fijó el propio fundador en el formulario).
    /// </summary>
    public static Result<Organization> Provision(string name, string slug, UserId? founderUserId, IDateTimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > NameMaxLength)
            return Result.Failure<Organization>(new Error("Organization.InvalidName", $"Organization name must be between {NameMinLength} and {NameMaxLength} characters"));

        var slugResult = Slug.Create(slug);
        if (slugResult.IsFailure)
            return Result.Failure<Organization>(slugResult.Error);

        var organization = new Organization(OrganizationId.Create(), name.Trim(), slugResult.Value, clock);
        organization.AddDomainEvent(new OrganizationProvisioned(organization.Id, organization.Name, organization.Slug.Value, founderUserId?.Value, clock.UtcNow));

        if (founderUserId is not null)
        {
            var addResult = organization.AddMembership(founderUserId, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock);
            if (addResult.IsFailure)
                return Result.Failure<Organization>(addResult.Error); // Inalcanzable en una org recién creada; defensa en profundidad.
        }

        return Result.Success(organization);
    }

    /// <summary>
    /// Añade un miembro (invitación US-5 o fundador). Emite siempre <c>MemberInvited</c> y, si
    /// nace activo, también <c>MemberActivated</c>. Un usuario solo tiene una membership por
    /// organización; la unicidad GLOBAL de <c>UserId</c> la arbitra el índice único de BD (F-01).
    /// </summary>
    public Result AddMembership(UserId userId, Role role, MembershipStatus status, bool passwordChangeRequired, IDateTimeProvider clock)
    {
        if (_memberships.Any(membership => membership.UserId.Equals(userId)))
            return Result.Failure(new Error("Organization.UserAlreadyMember", "This user already has a membership in the organization"));

        if (status == MembershipStatus.Deactivated)
            return Result.Failure(new Error("Organization.InvalidInitialStatus", "A membership cannot be created as Deactivated"));

        var membership = Membership.Create(Id, userId, role, status, passwordChangeRequired, clock);
        _memberships.Add(membership);

        AddDomainEvent(new MemberInvited(Id, membership.Id, userId, role.Value, passwordChangeRequired, clock.UtcNow));
        if (status == MembershipStatus.Active)
            AddDomainEvent(new MemberActivated(Id, membership.Id, userId, clock.UtcNow));

        return Result.Success();
    }

    /// <summary>Cambia el rol de un miembro (válido en <c>Invited</c> y <c>Active</c>; US-5).</summary>
    public Result ChangeRole(MembershipId membershipId, Role newRole, IDateTimeProvider clock) =>
        ApplyMemberChanges(membershipId, newRole, null, clock);

    /// <summary>Cambia el estado de un miembro (transiciones de §6: Invited→Active, Active⇄Deactivated).</summary>
    public Result SetStatus(MembershipId membershipId, MembershipStatus newStatus, IDateTimeProvider clock) =>
        ApplyMemberChanges(membershipId, null, newStatus, clock);

    /// <summary>
    /// Aplicación atómica de rol y/o estado (PATCH de US-5): el invariante de último admin se
    /// evalúa sobre la COMBINACIÓN resultante antes de mutar nada, de modo que una operación
    /// combinada que dejara la org sin admin activo falla y no deja estado parcial (H11).
    /// Fijar el valor ya vigente es un no-op exitoso (idempotente).
    /// </summary>
    public Result ApplyMemberChanges(MembershipId membershipId, Role? newRole, MembershipStatus? newStatus, IDateTimeProvider clock)
    {
        var membership = FindMembership(membershipId);
        if (membership is null)
            return Result.Failure(new Error("Organization.MembershipNotFound", "The requested membership does not belong to this organization"));

        var resultingRole = newRole ?? membership.Role;
        var resultingStatus = newStatus ?? membership.Status;

        var transitionFailure = ValidateTransitions(membership, resultingRole, resultingStatus);
        if (transitionFailure is not null)
            return transitionFailure;

        // Invariante crítico sobre la combinación resultante (spec §2/§5, H11): si tras la
        // operación este miembro ya no sería un admin activo y no queda OTRO admin activo,
        // la operación se rechaza con "Organization.LastActiveAdmin".
        var memberRemainsActiveAdmin =
            resultingStatus == MembershipStatus.Active && resultingRole.IsTenantAdmin;

        if (IsActive && !memberRemainsActiveAdmin && !HasOtherActiveTenantAdmin(membership))
            return Result.Failure(new Error("Organization.LastActiveAdmin", "The operation would leave the organization without an active TenantAdmin"));

        Apply(membership, newRole, newStatus, clock);
        return Result.Success();
    }

    /// <summary>
    /// Primer cambio de contraseña obligatorio (US-6): Application lo invoca a través de la raíz
    /// (hijas solo vía raíz), que emite <c>FirstPasswordChanged</c> al completarse.
    /// </summary>
    public Result CompleteFirstPasswordChange(MembershipId membershipId, IDateTimeProvider clock)
    {
        var membership = FindMembership(membershipId);
        if (membership is null)
            return Result.Failure(new Error("Organization.MembershipNotFound", "The requested membership does not belong to this organization"));

        var result = membership.CompleteFirstPasswordChange(clock);
        if (result.IsFailure)
            return result;

        AddDomainEvent(new FirstPasswordChanged(Id, membership.Id, membership.UserId, clock.UtcNow));
        return Result.Success();
    }

    private Membership? FindMembership(MembershipId membershipId) =>
        _memberships.FirstOrDefault(membership => membership.Id.Equals(membershipId));

    private bool HasOtherActiveTenantAdmin(Membership excluding) =>
        _memberships.Any(membership => !membership.Id.Equals(excluding.Id) && membership.IsActivelyTenantAdmin);

    /// <summary>
    /// Valida que la combinación pedida sea una transición permitida: nunca volver a
    /// <c>Invited</c> desde otro estado, y solo <c>Active</c> puede desactivarse
    /// (transiciones de §6). Los no-ops (mismo valor) son válidos.
    /// </summary>
    private static Result? ValidateTransitions(Membership membership, Role resultingRole, MembershipStatus resultingStatus)
    {
        if (resultingStatus == MembershipStatus.Invited && membership.Status != MembershipStatus.Invited)
            return Result.Failure(new Error("Membership.InvalidTransition", "A membership can only be Invited before its first activation"));

        if (resultingStatus == MembershipStatus.Deactivated && membership.Status != MembershipStatus.Active && membership.Status != MembershipStatus.Deactivated)
            return Result.Failure(new Error("Membership.InvalidTransition", "Only an Active membership can be deactivated"));

        if (resultingStatus == MembershipStatus.Deactivated && membership.Status == MembershipStatus.Deactivated && resultingRole != membership.Role)
            return Result.Failure(new Error("Membership.InvalidTransition", "Cannot change the role of a Deactivated membership"));

        return null;
    }

    /// <summary>
    /// Aplica los cambios ya validados en orden seguro: primero la activación (para que el cambio
    /// de rol sea posible sobre una membership reactivada) y después la desactivación.
    /// </summary>
    private void Apply(Membership membership, Role? newRole, MembershipStatus? newStatus, IDateTimeProvider clock)
    {
        var statusChanged = false;
        var roleChanged = newRole is not null && !newRole.Equals(membership.Role);

        if (newStatus == MembershipStatus.Active && membership.Status != MembershipStatus.Active)
        {
            var activateResult = membership.Activate(clock);
            if (activateResult.IsFailure)
                return; // Inalcanzable tras ValidateTransitions; defensa en profundidad.
            statusChanged = true;
        }

        if (roleChanged)
        {
            var previousRole = membership.Role; // Capturar ANTES de mutar: el evento lleva anterior→nuevo.
            membership.ChangeRole(newRole!);
            AddDomainEvent(new MemberRoleChanged(Id, membership.Id, membership.UserId, previousRole.Value, newRole!.Value, clock.UtcNow));
        }

        if (newStatus == MembershipStatus.Deactivated && membership.Status == MembershipStatus.Active)
        {
            membership.Deactivate(clock); // H-08 (004): DeactivatedAt se fija dentro de Membership
            statusChanged = true;
        }

        if (statusChanged)
        {
            if (membership.Status == MembershipStatus.Active)
                AddDomainEvent(new MemberActivated(Id, membership.Id, membership.UserId, clock.UtcNow));
            else
                AddDomainEvent(new MemberDeactivated(Id, membership.Id, membership.UserId, clock.UtcNow));
        }
    }
}
