using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.IdentityModel.Tokens.Jwt;

namespace Fixedfy.Infrastructure.Tests.Identity;

public sealed class IdentityInfrastructureTests
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    // ---------- 2.1 Argon2id ----------

    [Fact]
    public void Hash_Verify_Roundtrip()
    {
        var hasher = CreateHasher();

        var hash = hasher.Hash("Admin123!");

        Assert.StartsWith("argon2id$", hash, StringComparison.Ordinal);
        Assert.True(hasher.Verify("Admin123!", hash));
    }

    [Fact]
    public void Hash_DifferentPasswords_Fail()
    {
        var hasher = CreateHasher();

        var hash = hasher.Hash("Admin123!");

        Assert.False(hasher.Verify("Admin123?", hash));
        Assert.False(hasher.Verify(string.Empty, hash));
        Assert.False(hasher.Verify("Admin123!", "not-a-hash"));
    }

    // ---------- 2.3 JWT ----------

    [Fact]
    public void GenerateAccessToken_ContainsTenantId()
    {
        using var generator = CreateJwtGenerator();
        var userId = UserId.Create();
        var tenantId = Guid.NewGuid();

        var token = generator.GenerateAccessToken(userId, tenantId, _clock.UtcNow);
        var principal = generator.ValidateAccessToken(token.Token);

        Assert.NotNull(principal);
        Assert.Equal(userId.Value.ToString(), principal!.FindFirst("sub")!.Value);
        Assert.Equal(tenantId.ToString(), principal.FindFirst("tenant_id")!.Value);
    }

    [Fact]
    public void ValidateToken_InvalidSignature_Fails()
    {
        using var generator = CreateJwtGenerator();
        var token = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), _clock.UtcNow);

        var tampered = token.Token[..^2] + (token.Token[^2] == 'A' ? "BB" : "AA");

        Assert.Null(generator.ValidateAccessToken(tampered));
    }

    [Fact]
    public void ValidateToken_Expired_Fails()
    {
        using var generator = CreateJwtGenerator();
        var token = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), _clock.UtcNow.AddMinutes(-30));

        Assert.Null(generator.ValidateAccessToken(token.Token));
    }

    /// <summary>
    /// CO-S03 (tarea 8.4): el claim <c>iat</c> es LITERAL y proviene del reloj INYECTADO. Se emite
    /// con una hora desfasada 37 minutos del reloj del sistema: si la librería estampara su
    /// DateTime.UtcNow interno, el valor no coincidiría.
    /// </summary>
    [Fact]
    public void GenerateAccessToken_IatLiteral_UsesInjectedClock()
    {
        using var generator = CreateJwtGenerator();
        var issuedAt = _clock.UtcNow.AddMinutes(37); // distinto del reloj del sistema

        var token = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), issuedAt);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token.Token);
        var iatClaim = Assert.Single(jwt.Claims, claim => claim.Type == "iat");
        Assert.Equal(
            issuedAt.ToUnixTimeSeconds(),
            long.Parse(iatClaim.Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Cierre 2.6 (spec 002): en Production la clave no puede generarse en archivo; sin
    /// <c>Jwt:SigningKeyPem</c> el generador falla en cerrado en la construcción (startup), no
    /// emitiendo tokens con una clave efímera que otros nodos no podrían validar.
    /// </summary>
    [Fact]
    public void Jwt_ProductionWithoutSigningKey_Throws()
    {
        var jwtOptions = Options.Create(new JwtOptions
        {
            Issuer = "Fixedfy",
            Audience = "FixedfyApi",
            KeyId = "production-without-key",
            SigningKeyPem = null,
            SigningKeyPath = Path.Combine(Path.GetTempPath(), "fixedfy-jwt-tests", Guid.NewGuid().ToString("N") + ".pem"),
        });

        var exception = Assert.Throws<InvalidOperationException>(() => new JwtTokenGenerator(
            jwtOptions,
            Options.Create(new AuthOptions()),
            environmentName: "Production",
            timeProvider: new FixedTimeProvider(_clock.UtcNow)));

        Assert.Contains("SigningKeyPem", exception.Message, StringComparison.Ordinal);
    }

    // ---------- 2.4 Rate limiter ----------

    [Fact]
    public async Task RateLimit_AllowsUnderLimit()
    {
        var limiter = CreateRateLimiter(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));

        var first = await limiter.CheckAsync("k", maxRequests: 2, window: TimeSpan.FromMinutes(1));
        var second = await limiter.CheckAsync("k", maxRequests: 2, window: TimeSpan.FromMinutes(1));

        Assert.True(first.IsAllowed);
        Assert.True(second.IsAllowed);
        Assert.Equal(0, second.Remaining);
    }

    [Fact]
    public async Task RateLimit_BlocksOverLimit()
    {
        var limiter = CreateRateLimiter(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));

        await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(1));
        var blocked = await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(1));

        Assert.False(blocked.IsAllowed);
        Assert.True(blocked.RetryAfter > TimeSpan.Zero);
    }

    [Fact]
    public async Task RateLimit_FailClosed_OnCacheError()
    {
        var limiter = CreateRateLimiter(new ThrowingCache());

        await Assert.ThrowsAsync<RateLimiterUnavailableException>(
            () => limiter.CheckAsync("k", 10, TimeSpan.FromMinutes(1)));
    }

    // ---------- 2.2 Repositorios EF ----------

    [Fact]
    public async Task UserRepo_GetByEmail_Finds()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateDbContext(connection);

        var user = CreateUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var repository = new EfUserRepository(db);
        var found = await repository.FindByEmailAsync("admin@fixedfy.test");

        Assert.NotNull(found);
        Assert.Equal(user.Id, found!.Id);
    }

    [Fact]
    public async Task RefreshStore_Rotate_Works()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateDbContext(connection);

        var user = CreateUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var store = new EfRefreshTokenStore(db);
        var first = RefreshToken.Create(
            user.Id, user.TenantId!.Value, new string('a', 64), null, _clock.UtcNow.AddDays(7), _clock);
        await store.AddAsync(first);
        await store.SaveChangesAsync();

        first.Revoke("Rotated", _clock);
        var second = RefreshToken.Create(
            user.Id, user.TenantId.Value, new string('b', 64), first.TokenHash, _clock.UtcNow.AddDays(7), _clock);
        await store.AddAsync(second);
        await store.SaveChangesAsync();

        var found = await store.FindByHashAsync(new string('b', 64));
        Assert.NotNull(found);
        Assert.Equal(first.TokenHash, found!.PreviousTokenHash);

        var revoked = await store.RevokeAllForUserAsync(user.Id, "TokenReused");
        Assert.Equal(1, revoked);
    }

    [Fact]
    public async Task AuditLogger_PersistsEntry()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateDbContext(connection);

        var logger = new EfAuditLogger(db);
        await logger.LogAsync(new AuditLogEntry(
            Guid.NewGuid(), Guid.NewGuid(), "LoginFailed", "User", null, "{\"reason\":\"InvalidCredentials\"}", _clock.UtcNow));

        var stored = await db.AuditLogs.SingleAsync();
        Assert.Equal("LoginFailed", stored.Action);
        Assert.DoesNotContain("password", stored.Diff, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- 2.5 Migración + seed ----------

    [Fact]
    public async Task Migration_AppliesOnSqlite_AndSeedCreatesAdmin()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<FixedfyDbContext>().UseSqlite(connection).Options;

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSingleton(options);
        services.AddScoped<FixedfyDbContext>();
        services.AddScoped<Fixedfy.Application.Ports.ITenantContext>(_ => NullTenantContext.Instance);
        services.AddSingleton<Fixedfy.Domain.Identity.IPasswordHasher>(CreateHasher());
        services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(_clock);
        services.AddLogging();
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            await db.Database.MigrateAsync();
        }

        var runner = new DevSeedRunner(
            "Development",
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DevSeedRunner>.Instance,
            provider.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(),
            writeToDatabase: true);

        runner.Run();
        runner.Run(); // idempotente

        await using var checkScope = provider.CreateAsyncScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var admin = await checkDb.Users.SingleAsync();
        Assert.Equal("admin@fixedfy.test", admin.Email.Value);
        Assert.True(CreateHasher().Verify("Admin123!", admin.PasswordHash.Value));
    }

    // ---------- helpers ----------

    private static Argon2PasswordHasher CreateHasher()
        => new(Options.Create(new Argon2Options { MemoryKb = 8192, Iterations = 2, Parallelism = 1, SaltSize = 16 }));

    private JwtTokenGenerator CreateJwtGenerator(int accessTokenMinutes = 15)
        => new(
            Options.Create(new JwtOptions
            {
                Issuer = "Fixedfy",
                Audience = "FixedfyApi",
                KeyId = "test",
                SigningKeyPath = Path.Combine(Path.GetTempPath(), "fixedfy-jwt-tests", Guid.NewGuid().ToString("N") + ".pem"),
            }),
            Options.Create(new AuthOptions { AccessTokenMinutes = accessTokenMinutes }),
            environmentName: "Development",
            timeProvider: new FixedTimeProvider(_clock.UtcNow));

    private MemoryRateLimiter CreateRateLimiter(IDistributedCache cache) => new(cache, _clock);

    private User CreateUser() => User.Create(
        Email.Create("admin@fixedfy.test").Value,
        PasswordHash.CreateFromHash("hash"),
        Guid.NewGuid(),
        _clock).Value;

    private static FixedfyDbContext CreateDbContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        var db = new FixedfyDbContext(options, NullTenantContext.Instance);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class TestClock(DateTimeOffset now)
        : Fixedfy.Domain.Abstractions.IDateTimeProvider, Fixedfy.Application.Ports.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; private set; } = now;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ThrowingCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new InvalidOperationException("cache down");
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("cache down");
        public void Refresh(string key) => throw new InvalidOperationException("cache down");
        public Task RefreshAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("cache down");
        public void Remove(string key) => throw new InvalidOperationException("cache down");
        public Task RemoveAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("cache down");
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new InvalidOperationException("cache down");
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw new InvalidOperationException("cache down");
    }
}
