using Fixedfy.Domain.Events;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity.Events;

/// <summary>
/// Eventos de dominio de 2FA y privacidad RGPD (spec 004, §3). Mismo estilo que
/// <c>DomainEvents.cs</c> de 002 y <c>TenancyDomainEvents.cs</c> de 003: records con
/// <c>OccurredAt</c> inyectable para tests. Sin PII ni secretos en los payloads (nunca la cifra
/// TOTP, hashes, ni tokens de challenge); el tenant lo aporta Application (H7, patrón de
/// <c>UserLoggedIn</c> con <c>Guid.Empty</c> como cero-marcador cuando no lo pasa).
/// </summary>
public sealed record TwoFactorEnrollmentStarted(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>2FA activado (US-1): implica que existe ≥1 código de recuperación vigente (regla §6-2).</summary>
public sealed record TwoFactorActivated(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>2FA desactivado (US-5): limpia secreto, códigos y challenges (regla §6-2).</summary>
public sealed record TwoFactorDisabled(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>Códigos de recuperación sustituidos en bloque (US-4); el anterior bloque queda inválido.</summary>
public sealed record RecoveryCodesRegenerated(
    UserId UserId,
    Guid TenantId,
    int CodeCount,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>Un código de recuperación fue consumido (US-2); un solo uso (S-05).</summary>
public sealed record RecoveryCodeUsed(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Fallo de verificación del challenge (US-2). <paramref name="Locked"/> llega a <c>true</c> en
/// el quinto fallo: Application responde entonces <c>403 TwoFactorLocked</c>. Nunca lleva el
/// hash del token (no PII, sin oráculo).
/// </summary>
public sealed record TwoFactorChallengeFailed(
    UserId UserId,
    Guid TenantId,
    int FailedCount,
    bool Locked,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Supresión de cuenta RGPD (US-7): anonimización en sitio (email → placeholder, hash señuelo,
/// 2FA limpia, <c>IsActive=false</c>); el actor en auditoría es el GUID, sin PII.
/// </summary>
public sealed record AccountDeleted(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Anonimización por el job de retención (US-8): actor de SISTEMA (sin humano); lo emite el flujo
/// de retención (Application/BE-02), no <c>User.Anonymize</c> (que emite <c>AccountDeleted</c>).
/// Como <c>IDomainEvent</c> es a la vez <c>INotification</c> (patrón MediatR), el job puede
/// publicarla directamente para alimentar auditoría/Notification sin pasar por un agregado.
/// </summary>
public sealed record RetentionAnonymized(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}
