using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Gestión de un usuario por el Admin (spec 003, US-5/H11): activación/desactivación y/o cambio de
/// rol en UNA mutación atómica — el invariante de último admin lo evalúa la raíz
/// <c>Organization.ApplyMemberChanges</c> sobre la COMBINACIÓN resultante, nunca campo a campo.
/// El cuerpo exige al menos un campo (validador ⇒ 400); el permiso <c>User:Manage</c> se verifica
/// EN EL HANDLER contra la membership activa en BD (AGENTS §13).
/// </summary>
/// <remarks>
/// <para>
/// <paramref name="TenantId"/> y <paramref name="ActorId"/> derivan del token autenticado; el
/// <paramref name="TargetUserId"/> es el recurso <c>/users/{id}</c>. Target de otra organización
/// ⇒ <c>UserNotFound</c> (404, no filtra existencias); target == actor ⇒ <c>SelfManagement</c>
/// (409, §2 transversal).
/// </para>
/// <para>
/// El contrato (§5) envía <c>status</c> en minúsculas (<c>"active"|"deactivated"</c>); el handler
/// mapea de forma tolerante a mayúsculas a los valores canónicos del VO
/// (<c>MembershipStatus.Active/Deactivated</c>). El rol viaja tal cual (<c>TenantAdmin|Agent|Reporter</c>,
/// VO sensible a mayúsculas). Cambiar el rol de una membership <c>Deactivated</c> es inválido
/// (transiciones de §6, error de dominio <c>Membership.InvalidTransition</c> ⇒ 409 en Api).
/// </para>
/// <para>
/// BK-03 (AUD-01): la transición EFECTIVA a <c>Deactivated</c> REVOCa los refresh tokens del
/// target en el MISMO commit (el almacén comparte el DbContext scoped del repositorio de
/// organizaciones: un único <c>SaveChanges</c> ⇒ una única transacción, H3). Desactivar →
/// reactivar NO renace una sesión sin re-autenticación; el reuso del token revocado cae además
/// en la cascada <c>TokenReused</c> (spec 002). Las demás transiciones no tocan los tokens.
/// </para>
/// </remarks>
public sealed record ManageUserCommand(
    Guid TenantId,
    Guid ActorId,
    Guid TargetUserId,
    string? Status = null,
    string? Role = null,
    string? IpAddress = null) : ICommand<Result<ManagedUser>>;

/// <summary>
/// Estado resultante para la respuesta 200 de T5. Los valores <c>Previous*</c> SOLO alimentan el
/// diff de auditoría (rol/estado anterior→nuevo, US-8): T5 los excluye del cuerpo del contrato.
/// </summary>
public sealed record ManagedUser(
    Guid UserId,
    string Role,
    string Status,
    bool PasswordChangeRequired,
    string? PreviousRole = null,
    string? PreviousStatus = null);

public sealed class ManageUserCommandValidator : AbstractValidator<ManageUserCommand>
{
    public ManageUserCommandValidator()
    {
        RuleFor(x => x.TenantId).NotEmpty();
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.TargetUserId).NotEmpty();

        // H11: el cuerpo exige al menos un campo (400 si ambos ausentes).
        RuleFor(x => x)
            .Must(request => request.Status is not null || request.Role is not null)
            .WithMessage("At least one of 'status' or 'role' is required");

        // Contrato §5: status ∈ { "active", "deactivated" } (mapeo tolerante a mayúsculas).
        RuleFor(x => x.Status)
            .Must(status => status is null
                || status.Trim().ToLowerInvariant() is "active" or "deactivated")
            .WithMessage("Status must be 'active' or 'deactivated'");

        // El rol lo valida el VO de dominio; aquí solo forma.
        RuleFor(x => x.Role)
            .MaximumLength(32);
    }
}

public sealed class ManageUserCommandHandler(
    IOrganizationRepository organizations,
    IMembershipPermissionsResolver permissions,
    IRefreshTokenStore refreshTokens,
    IDateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<ManageUserCommand, Result<ManagedUser>>
{
    public async Task<Result<ManagedUser>> Handle(ManageUserCommand request, CancellationToken cancellationToken)
    {
        // Autorización en el handler (AGENTS §13/§14), resuelta por BD por petición (D5/US-4).
        if (!await permissions.HasPermissionAsync(
                UserId.From(request.ActorId),
                request.TenantId,
                Authorization.Permissions.UserManage,
                cancellationToken))
        {
            return Result.Failure<ManagedUser>(TenancyErrors.Forbidden);
        }

        // Transversal §2: ningún actor puede autogerir su propio rol/estado (409).
        if (request.TargetUserId == request.ActorId)
        {
            return Result.Failure<ManagedUser>(TenancyErrors.SelfManagement);
        }

        // Target de otra organización o inexistente ⇒ 404 (no filtra existencias, US-7).
        var organization = await organizations.GetByIdIncludingMembershipsAsync(
            OrganizationId.From(request.TenantId),
            cancellationToken);
        if (organization is null)
        {
            return Result.Failure<ManagedUser>(TenancyErrors.OrganizationNotFound);
        }

        var targetUserId = UserId.From(request.TargetUserId);
        var membership = organization.Memberships.FirstOrDefault(member => member.UserId == targetUserId);
        if (membership is null)
        {
            return Result.Failure<ManagedUser>(TenancyErrors.UserNotFound);
        }

        // Mapeo del contrato (status en minúsculas) a los VOs canónicos; el rol pasa tal cual.
        MembershipStatus? newStatus = null;
        if (request.Status is not null)
        {
            var normalized = request.Status.Trim().ToLowerInvariant();
            newStatus = normalized == "active" ? MembershipStatus.Active : MembershipStatus.Deactivated;
        }

        Role? newRole = null;
        if (request.Role is not null)
        {
            var roleResult = Role.Create(request.Role);
            if (roleResult.IsFailure)
            {
                return Result.Failure<ManagedUser>(roleResult.Error);
            }

            newRole = roleResult.Value;
        }

        var previousRole = membership.Role.Value;
        var previousStatus = membership.Status.Value;

        // Aplicación ATÓMICA (H11): la raíz valida transiciones y el invariante de último admin
        // sobre la COMBINACIÓN resultante antes de mutar nada (sin estado parcial).
        var applyResult = organization.ApplyMemberChanges(membership.Id, newRole, newStatus, clock);
        if (applyResult.IsFailure)
        {
            // Organization.LastActiveAdmin (⇒ 422 en Api), Membership.InvalidTransition (⇒ 409):
            // errores de dominio con su código original (fuente única).
            return Result.Failure<ManagedUser>(applyResult.Error);
        }

        // BK-03 (AUD-01): solo la transición EFECTIVA Active/Invited → Deactivated revoca los
        // refresh tokens del target (un no-op Desactivado→Desactivado no repite la revocación).
        // La mutación viaja en el change tracker del DbContext COMPARTIDO con el repositorio:
        // el SaveChanges de abajo la confirma en el MISMO commit que el cambio de membership
        // (patrón de ChangeOwnPasswordCommand, H3). Si el guardado falla, la revocación cae con
        // él (sin sesiones huérfanas ni éxito parcial).
        if (newStatus == MembershipStatus.Deactivated
            && !string.Equals(previousStatus, MembershipStatus.Deactivated.Value, StringComparison.Ordinal))
        {
            await refreshTokens.RevokeAllForUserAsync(targetUserId, "MemberDeactivated", cancellationToken);
        }

        // El membership del agregado se mutó vía la raíz; el guardado es el único commit (H3).
        await organizations.SaveChangesAsync(cancellationToken);

        await PublishDomainEventsAsync(organization, cancellationToken);

        return Result.Success(new ManagedUser(
            request.TargetUserId,
            membership.Role.Value,
            membership.Status.Value,
            membership.PasswordChangeRequired,
            newRole is not null ? previousRole : null,
            newStatus is not null ? previousStatus : null));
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
