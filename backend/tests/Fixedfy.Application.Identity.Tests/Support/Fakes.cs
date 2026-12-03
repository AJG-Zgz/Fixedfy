using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Tests.Support;

public sealed class FakeClock : IDateTimeProvider
{
    public FakeClock(DateTimeOffset now) => UtcNow = now;

    public DateTimeOffset UtcNow { get; private set; }

    public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
}

public sealed class FakePasswordHasher : IPasswordHasher
{
    public string Hash(string password) => "H:" + password;

    public bool Verify(string password, string hash) => hash == Hash(password);
}

public sealed class InMemoryUserRepository(params User[] users) : IUserRepository
{
    private readonly List<User> _users = [.. users];

    public Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(u => u.Email.Value == normalizedEmail));

    public Task<User?> GetByIdAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(u => u.Id == userId));

    public Task AddAsync(User user, CancellationToken cancellationToken = default)
    {
        _users.Add(user);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class InMemoryRefreshTokenStore : IRefreshTokenStore
{
    public List<RefreshToken> Tokens { get; } = [];

    public Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default)
    {
        Tokens.Add(token);
        return Task.CompletedTask;
    }

    public Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Task.FromResult(Tokens.FirstOrDefault(t => t.TokenHash == tokenHash));

    public Task<int> RevokeAllForUserAsync(UserId userId, string reason, CancellationToken cancellationToken = default)
    {
        var affected = 0;
        foreach (var token in Tokens.Where(t => t.UserId == userId && !t.IsRevoked))
        {
            token.Revoke(reason, new FakeClock(DateTimeOffset.UtcNow));
            affected++;
        }

        return Task.FromResult(affected);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class FakeRateLimiter : IRateLimiter
{
    public RateLimitDecision Decision { get; set; } = RateLimitDecision.Allow(9);
    public Exception? Failure { get; set; }
    public int Calls { get; private set; }

    public Task<RateLimitDecision> CheckAsync(string partitionKey, int maxRequests, TimeSpan window, CancellationToken cancellationToken = default)
    {
        Calls++;
        if (Failure is not null)
        {
            throw Failure;
        }

        return Task.FromResult(Decision);
    }
}

public sealed class FakeJwtTokenGenerator : IJwtTokenGenerator
{
    public AccessToken GenerateAccessToken(UserId userId, Guid tenantId, DateTimeOffset issuedAt)
        => new($"access-token-{userId}-{tenantId}", issuedAt.AddMinutes(15));
}

public sealed class FakeMembershipResolver(Guid? tenantId) : IMembershipResolver
{
    public Task<Guid?> ResolveTenantIdAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult(tenantId);
}

public sealed class RecordingAuditLogger : IAuditLogger
{
    public List<AuditLogEntry> Entries { get; } = [];

    public Task LogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

public static class TestUsers
{
    public static User CreateUser(
        Guid? tenantId,
        string email = "user@fixedfy.test",
        string password = "Secret123!",
        FakeClock? clock = null)
    {
        clock ??= new FakeClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        return User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(new FakePasswordHasher().Hash(password)),
            tenantId,
            clock).Value;
    }

    public static RefreshToken CreateToken(
        User user,
        string secret,
        Guid tenantId,
        FakeClock clock,
        string? previousHash = null,
        TimeSpan? lifetime = null)
        => RefreshToken.Create(
            user.Id,
            tenantId,
            RefreshTokenSecret.Hash(secret),
            previousHash,
            clock.UtcNow.Add(lifetime ?? TimeSpan.FromDays(7)),
            clock);
}
