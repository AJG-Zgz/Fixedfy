using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Events;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

public sealed class User : AggregateRoot<UserId>
{
    public Email Email { get; private set; } = null!;
    public PasswordHash PasswordHash { get; private set; } = null!;
    public Guid? TenantId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public int AccessFailedCount { get; private set; }
    public DateTimeOffset? LockoutEnd { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }

    private User() { } // EF Core

    private User(UserId id, Email email, PasswordHash passwordHash, Guid? tenantId, IDateTimeProvider clock)
        : base(id)
    {
        Email = email;
        PasswordHash = passwordHash;
        TenantId = tenantId;
        CreatedAt = clock.UtcNow;
    }

    public static Result<User> Create(Email email, PasswordHash passwordHash, Guid? tenantId, IDateTimeProvider clock)
    {
        if (email.Value.Contains('@') == false)
            return Result.Failure<User>(new Error("User.InvalidEmail", "Email is invalid"));

        if (string.IsNullOrEmpty(passwordHash.Value))
            return Result.Failure<User>(new Error("User.EmptyPasswordHash", "Password hash cannot be empty"));

        return Result.Success(new User(UserId.Create(), email, passwordHash, tenantId, clock));
    }

    public Result RecordLoginSuccess(IDateTimeProvider clock)
    {
        if (!IsActive)
            return Result.Failure(new Error("User.Inactive", "User account is inactive"));

        if (IsLockedOut(clock))
            return Result.Failure(new Error("User.LockedOut", $"Account is locked until {LockoutEnd:O}"));

        AccessFailedCount = 0;
        LockoutEnd = null;
        LastLoginAt = clock.UtcNow;

        AddDomainEvent(new UserLoggedIn(Id, TenantId ?? Guid.Empty, "system", "system", clock.UtcNow));
        return Result.Success();
    }

    public Result RecordLoginFailure(int maxAttempts, TimeSpan lockoutWindow, IDateTimeProvider clock)
    {
        AccessFailedCount++;

        if (AccessFailedCount >= maxAttempts)
        {
            LockoutEnd = clock.UtcNow.Add(lockoutWindow);
            AddDomainEvent(new AccountLocked(Id, TenantId ?? Guid.Empty, LockoutEnd.Value, clock.UtcNow));
        }

        AddDomainEvent(new LoginFailed(Email.Value, "system", "system", "InvalidCredentials", clock.UtcNow));
        return Result.Success();
    }

    public bool IsLockedOut(IDateTimeProvider clock) => LockoutEnd.HasValue && LockoutEnd.Value > clock.UtcNow;

    public void UnlockIfExpired(IDateTimeProvider clock)
    {
        if (LockoutEnd.HasValue && LockoutEnd.Value <= clock.UtcNow)
        {
            LockoutEnd = null;
            AccessFailedCount = 0;
        }
    }

    public void SetTenantId(Guid tenantId) => TenantId = tenantId;

    public void Deactivate() => IsActive = false;
}