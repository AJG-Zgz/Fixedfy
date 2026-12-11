using Fixedfy.Domain.Events;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity.Events;

/// <summary>
/// Eventos de dominio de tenancy (spec 003, §3). Alimentan la auditoría de §8 (sin PII: nunca
/// email ni contraseñas en los payloads) y futuros consumidores (Notification 009). Estilo de
/// <c>DomainEvents.cs</c> de 002: records con <c>OccurredAt</c> inyectable para tests.
/// </summary>
public sealed record OrganizationProvisioned(
    OrganizationId OrganizationId,
    string Name,
    string Slug,
    Guid? FounderUserId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record MemberInvited(
    OrganizationId OrganizationId,
    MembershipId MembershipId,
    UserId UserId,
    string Role,
    bool PasswordChangeRequired,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record MemberActivated(
    OrganizationId OrganizationId,
    MembershipId MembershipId,
    UserId UserId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record MemberDeactivated(
    OrganizationId OrganizationId,
    MembershipId MembershipId,
    UserId UserId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record MemberRoleChanged(
    OrganizationId OrganizationId,
    MembershipId MembershipId,
    UserId UserId,
    string PreviousRole,
    string NewRole,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Primer cambio de contraseña completado (US-6). Lo emite la raíz
/// <c>Organization</c> vía <c>CompleteFirstPasswordChange</c>; implica (si procedía) la
/// activación de la membership, por lo que no se emite además <c>MemberActivated</c>.
/// </summary>
public sealed record FirstPasswordChanged(
    OrganizationId OrganizationId,
    MembershipId MembershipId,
    UserId UserId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}
