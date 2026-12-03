using Fixedfy.Domain.Events;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity.Events;

public sealed record UserLoggedIn(
    UserId UserId,
    Guid TenantId,
    string IpAddress,
    string UserAgent,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record LoginFailed(
    string Email,
    string IpAddress,
    string UserAgent,
    string Reason,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record TokenRefreshed(
    UserId UserId,
    Guid TenantId,
    string IpAddress,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record TokenReused(
    UserId UserId,
    Guid TenantId,
    string IpAddress,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record UserLoggedOut(
    UserId UserId,
    Guid TenantId,
    bool AllDevices,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record AccountLocked(
    UserId UserId,
    Guid TenantId,
    DateTimeOffset LockoutEnd,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}