using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

/// <summary>
/// Entidad hija del agregado <c>Organization</c> (spec 003, §3): el tenant activo y el rol viven
/// aquí (D4). <b>Solo se manipula a través de la raíz</b>: los comportamientos internos
/// (<see cref="Activate"/>, <see cref="Deactivate"/>, <see cref="ChangeRole"/>) son
/// <c>internal</c> y los expone <c>Organization</c>, que además emite los eventos de dominio
/// (una entidad hija no lleva eventos; el patrón <c>AddDomainEvent</c> vive en la raíz).
/// </summary>
public sealed class Membership : Entity<MembershipId>
{
    public OrganizationId OrganizationId { get; private set; } = null!;
    public UserId UserId { get; private set; } = null!;
    public Role Role { get; private set; } = null!;
    public MembershipStatus Status { get; private set; } = null!;

    /// <summary>
    /// Obligatorio en invitaciones (contraseña temporal fijada por el Admin): se limpia con el
    /// primer cambio de contraseña (<see cref="CompleteFirstPasswordChange"/>).
    /// </summary>
    public bool PasswordChangeRequired { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Primer alta efectiva; una reactivación (Deactivated → Active) no lo sobreescribe.</summary>
    public DateTimeOffset? ActivatedAt { get; private set; }

    /// <summary>
    /// Instante de la desactivación VIGENTE (spec 004, §3/US-6/US-8): base del export y del job
    /// de retención. Se fija en <see cref="Deactivate"/> (H-08) y, por DECISIÓN de BE-01
    /// documentada, al REACTIVAR vuelve a <c>null</c>: una membership <c>Active</c> ya no está
    /// desactivada, y conservar el instante histórico haría que el export (US-6, campo
    /// <c>deactivatedAt</c>) mostrase una desactivación inexistente. El histórico completo vive
    /// en el AuditLog. Tras una re-desactivación se fija el NUEVO instante (el reloj de
    /// retención reinicia).
    /// </summary>
    public DateTimeOffset? DeactivatedAt { get; private set; }

    private Membership() { } // EF Core

    private Membership(
        MembershipId id,
        OrganizationId organizationId,
        UserId userId,
        Role role,
        MembershipStatus status,
        bool passwordChangeRequired,
        IDateTimeProvider clock)
        : base(id)
    {
        OrganizationId = organizationId;
        UserId = userId;
        Role = role;
        Status = status;
        PasswordChangeRequired = passwordChangeRequired;
        CreatedAt = clock.UtcNow;
        ActivatedAt = status == MembershipStatus.Active ? clock.UtcNow : null;
    }

    /// <summary>
    /// Fábrica interna: solo invocable desde la raíz <c>Organization</c>. No admite nacer
    /// <c>Deactivated</c> (no hay camino de negocio que lo justifique en el MVP).
    /// </summary>
    internal static Membership Create(
        OrganizationId organizationId,
        UserId userId,
        Role role,
        MembershipStatus status,
        bool passwordChangeRequired,
        IDateTimeProvider clock)
    {
        if (status == MembershipStatus.Deactivated)
            throw new InvalidOperationException("A membership cannot be created as Deactivated");

        return new Membership(MembershipId.Create(), organizationId, userId, role, status, passwordChangeRequired, clock);
    }

    /// <summary>¿Es hoy un admin activo de la organización? Base del invariante de último admin.</summary>
    internal bool IsActivelyTenantAdmin =>
        Status == MembershipStatus.Active && Role.IsTenantAdmin;

    /// <summary>
    /// Transición <c>Invited → Active</c> o <c>Deactivated → Active</c>. Conserva
    /// <c>PasswordChangeRequired</c> tal cual (solo <see cref="CompleteFirstPasswordChange"/> lo
    /// limpia) y no sobreescribe <see cref="ActivatedAt"/> si ya existía. Limpia
    /// <see cref="DeactivatedAt"/> (la desactivación ya no está vigente; decisión documentada en
    /// el comentario de la propiedad y fijada por test de BE-01).
    /// </summary>
    internal Result Activate(IDateTimeProvider clock)
    {
        if (Status == MembershipStatus.Active)
            return Result.Failure(new Error("Membership.InvalidTransition", "Cannot activate a membership that is already Active"));

        Status = MembershipStatus.Active;
        ActivatedAt ??= clock.UtcNow;
        DeactivatedAt = null;
        return Result.Success();
    }

    /// <summary>
    /// Transición <c>Active → Deactivated</c>: corta el acceso de inmediato (US-4) y fija
    /// <see cref="DeactivatedAt"/> con el reloj inyectado (H-08: la mutación vive aquí, la
    /// expone la raíz <c>Organization</c>; base del job de retención de 004).
    /// </summary>
    internal Result Deactivate(IDateTimeProvider clock)
    {
        if (Status != MembershipStatus.Active)
            return Result.Failure(new Error("Membership.InvalidTransition", "Only an Active membership can be deactivated"));

        Status = MembershipStatus.Deactivated;
        DeactivatedAt = clock.UtcNow;
        return Result.Success();
    }

    /// <summary>Cambio de rol: válido en <c>Invited</c> (fijar rol antes de activar) y en <c>Active</c>.</summary>
    internal Result ChangeRole(Role newRole)
    {
        if (Status == MembershipStatus.Deactivated)
            return Result.Failure(new Error("Membership.InvalidTransition", "Cannot change the role of a Deactivated membership"));

        Role = newRole;
        return Result.Success();
    }

    /// <summary>La contraseña temporal fue sustituida: se desbloquea el acceso completo (US-6).</summary>
    internal void ClearPasswordChangeRequired() => PasswordChangeRequired = false;

    /// <summary>
    /// Primer cambio de contraseña obligatorio (US-6): limpia
    /// <see cref="PasswordChangeRequired"/> y, si la membership estaba <c>Invited</c>, la pasa a
    /// <c>Active</c>. Lo invoca Application a través de la raíz
    /// <c>Organization.CompleteFirstPasswordChange</c>, que emite <c>FirstPasswordChanged</c>.
    /// </summary>
    internal Result CompleteFirstPasswordChange(IDateTimeProvider clock)
    {
        if (!PasswordChangeRequired)
            return Result.Failure(new Error("Membership.PasswordChangeNotRequired", "This membership does not require a password change"));

        ClearPasswordChangeRequired();

        if (Status == MembershipStatus.Invited)
        {
            Status = MembershipStatus.Active;
            ActivatedAt ??= clock.UtcNow;
        }

        return Result.Success();
    }
}
