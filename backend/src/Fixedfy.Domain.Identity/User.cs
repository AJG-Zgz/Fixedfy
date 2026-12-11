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
    // Spec 003, ola 2 (H4/D4/F-02): el campo `TenantId` ha sido RETIRADO. El tenant activo y el
    // rol viven EXCLUSIVAMENTE en `Membership{UserId, OrganizationId, Role, Status}`; cualquier
    // lectura de tenant sale de `IMembershipResolver` (snapshot de membership). El
    // `RefreshToken.TenantId` se conserva: es un DATO del token, no de identidad.
    public bool IsActive { get; private set; } = true;
    public int AccessFailedCount { get; private set; }
    public DateTimeOffset? LockoutEnd { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }

    private User() { } // EF Core

    private User(UserId id, Email email, PasswordHash passwordHash, IDateTimeProvider clock)
        : base(id)
    {
        Email = email;
        PasswordHash = passwordHash;
        CreatedAt = clock.UtcNow;
    }

    public static Result<User> Create(Email email, PasswordHash passwordHash, IDateTimeProvider clock)
    {
        if (email.Value.Contains('@') == false)
            return Result.Failure<User>(new Error("User.InvalidEmail", "Email is invalid"));

        if (string.IsNullOrEmpty(passwordHash.Value))
            return Result.Failure<User>(new Error("User.EmptyPasswordHash", "Password hash cannot be empty"));

        return Result.Success(new User(UserId.Create(), email, passwordHash, clock));
    }

    public Result RecordLoginSuccess(IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (!IsActive)
            return Result.Failure(new Error("User.Inactive", "User account is inactive"));

        if (IsLockedOut(clock))
            return Result.Failure(new Error("User.LockedOut", $"Account is locked until {LockoutEnd:O}"));

        AccessFailedCount = 0;
        LockoutEnd = null;
        LastLoginAt = clock.UtcNow;

        // H7 (spec 003, design §2.10): el tenant del evento lo aporta Application desde la
        // membership resuelta (D4/F-02); sin parámetro queda Guid.Empty (cero como marcador de
        // evento sin tenant, no una lectura de identidad).
        AddDomainEvent(new UserLoggedIn(Id, tenantId ?? Guid.Empty, "system", "system", clock.UtcNow));
        return Result.Success();
    }

    public Result RecordLoginFailure(int maxAttempts, TimeSpan lockoutWindow, IDateTimeProvider clock, Guid? tenantId = null)
    {
        AccessFailedCount++;

        if (AccessFailedCount >= maxAttempts)
        {
            LockoutEnd = clock.UtcNow.Add(lockoutWindow);
            // H7: tenant derivado de la membership resuelta por Application (nunca de identidad).
            AddDomainEvent(new AccountLocked(Id, tenantId ?? Guid.Empty, LockoutEnd.Value, clock.UtcNow));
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

    // Spec 003, ola 2: `SetTenantId` RETIRADO con la columna (D4/H4). El tenant vive en
    // `Membership`; ningún agregado de identidad lleva tenant.

    /// <summary>
    /// Sustituye el hash de contraseña (spec 003, US-6: primer cambio obligatorio; la nueva
    /// contraseña ya fue validada con el VO <c>Password</c> y hasheada con Argon2id por
    /// Application). Lo invoca el caso de uso a través del agregado; nunca se persiste la
    /// contraseña en claro.
    /// </summary>
    public Result ChangePassword(PasswordHash newPassword)
    {
        if (string.IsNullOrEmpty(newPassword.Value))
            return Result.Failure(new Error("User.EmptyPasswordHash", "Password hash cannot be empty"));

        PasswordHash = newPassword;
        return Result.Success();
    }

    public void Deactivate() => IsActive = false;
}