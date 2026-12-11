using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

public class UserTests
{
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void User_Create_ValidEmail_SetsProps()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");

        var result = User.Create(email, passwordHash, _clock);

        result.IsSuccess.Should().BeTrue();
        var user = result.Value;
        user.Email.Should().Be(email);
        user.PasswordHash.Should().Be(passwordHash);
        user.IsActive.Should().BeTrue();
        user.AccessFailedCount.Should().Be(0);
        user.LockoutEnd.Should().BeNull();
        user.CreatedAt.Should().Be(_clock.UtcNow);
        user.LastLoginAt.Should().BeNull();
    }

    /// <summary>Spec 003, ola 2 (D4/F-02): el agregado User NO lleva tenant; vive en Membership.</summary>
    [Fact]
    public void User_Create_HasNoTenantField()
    {
        var user = User.Create(
            Email.Create("test@example.com").Value,
            PasswordHash.CreateFromHash("hashed-password"),
            _clock).Value;

        // El tipo no expone TenantId ni SetTenantId: el acceso por reflexión también falla.
        typeof(User).GetProperty("TenantId").Should().BeNull();
        typeof(User).GetMethod("SetTenantId").Should().BeNull();
    }

    [Fact]
    public void User_Create_EmptyPasswordHash_ReturnsFailure()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("");

        var result = User.Create(email, passwordHash, _clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyPasswordHash");
    }

    [Fact]
    public void User_RecordLoginSuccess_SetsLastLoginAndResetsFailures()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");
        var user = User.Create(email, passwordHash, _clock).Value;

        user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);
        user.AccessFailedCount.Should().Be(1);

        var result = user.RecordLoginSuccess(_clock);

        result.IsSuccess.Should().BeTrue();
        user.AccessFailedCount.Should().Be(0);
        user.LockoutEnd.Should().BeNull();
        user.LastLoginAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public void User_RecordLoginFailure_IncrementsCounter()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");
        var user = User.Create(email, passwordHash, _clock).Value;

        user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);

        user.AccessFailedCount.Should().Be(1);
        user.LockoutEnd.Should().BeNull();
    }

    [Fact]
    public void User_RecordLoginFailure_LocksOutAfter5Attempts()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");
        var user = User.Create(email, passwordHash, _clock).Value;

        for (int i = 0; i < 5; i++)
        {
            user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);
        }

        user.AccessFailedCount.Should().Be(5);
        user.LockoutEnd.Should().NotBeNull();
        user.LockoutEnd!.Value.Should().BeCloseTo(_clock.UtcNow.AddMinutes(15), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void User_IsLockedOut_RespectsLockoutEnd()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");
        var user = User.Create(email, passwordHash, _clock).Value;

        for (int i = 0; i < 5; i++)
        {
            user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);
        }

        user.IsLockedOut(_clock).Should().BeTrue();

        _clock.Advance(TimeSpan.FromMinutes(16));
        user.UnlockIfExpired(_clock);

        user.IsLockedOut(_clock).Should().BeFalse();
        user.AccessFailedCount.Should().Be(0);
        user.LockoutEnd.Should().BeNull();
    }

    [Fact]
    public void User_RecordLoginSuccess_WhenLocked_ReturnsFailure()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");
        var user = User.Create(email, passwordHash, _clock).Value;

        for (int i = 0; i < 5; i++)
        {
            user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);
        }

        var result = user.RecordLoginSuccess(_clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.LockedOut");
    }

    [Fact]
    public void User_RecordLoginSuccess_WhenInactive_ReturnsFailure()
    {
        var email = Email.Create("test@example.com").Value;
        var passwordHash = PasswordHash.CreateFromHash("hashed-password");
        var user = User.Create(email, passwordHash, _clock).Value;

        user.Deactivate();

        var result = user.RecordLoginSuccess(_clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.Inactive");
    }

    private sealed class FakeDateTimeProvider : IDateTimeProvider
    {
        private DateTimeOffset _now;

        public FakeDateTimeProvider(DateTimeOffset now) => _now = now;

        public DateTimeOffset UtcNow => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}