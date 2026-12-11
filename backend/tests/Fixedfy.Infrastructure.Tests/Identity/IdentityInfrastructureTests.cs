using System.Text.Json;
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
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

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

        var token = generator.GenerateAccessToken(userId, tenantId, "acme", _clock.UtcNow);
        var principal = generator.ValidateAccessToken(token.Token);

        Assert.NotNull(principal);
        Assert.Equal(userId.Value.ToString(), principal!.FindFirst("sub")!.Value);
        Assert.Equal(tenantId.ToString(), principal.FindFirst("tenant_id")!.Value);
    }

    /// <summary>
    /// H8 (spec 003): el claim <c>tenant_slug</c> se emite desde la membership resuelta en BD
    /// (login/refresh); el guard <c>X-Tenant-Slug</c> lo contrasta claim-vs-cabecera sin lookup.
    /// La constante es la MISMA que consume <c>JwtTenantContext.TenantSlugClaim</c> en Api.
    /// </summary>
    [Fact]
    public void GenerateAccessToken_EmitsTenantSlugClaim()
    {
        using var generator = CreateJwtGenerator();
        var userId = UserId.Create();
        var tenantId = Guid.NewGuid();

        var token = generator.GenerateAccessToken(userId, tenantId, "acme-soporte", _clock.UtcNow);
        var principal = generator.ValidateAccessToken(token.Token);

        Assert.NotNull(principal);
        Assert.Equal("acme-soporte", principal!.FindFirst(JwtTokenGenerator.TenantSlugClaim)!.Value);
        Assert.Equal(JwtTokenGenerator.TenantSlugClaim, "tenant_slug");
    }

    /// <summary>Fail-closed: nunca se emite un token sin slug (el guard de Api lo exigiría).</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void GenerateAccessToken_EmptySlug_Throws(string slug)
    {
        using var generator = CreateJwtGenerator();

        Assert.Throws<ArgumentException>(
            () => generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), slug, _clock.UtcNow));
    }

    [Fact]
    public void ValidateToken_InvalidSignature_Fails()
    {
        using var generator = CreateJwtGenerator();
        var token = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), "acme", _clock.UtcNow);

        var tampered = token.Token[..^2] + (token.Token[^2] == 'A' ? "BB" : "AA");

        Assert.Null(generator.ValidateAccessToken(tampered));
    }

    [Fact]
    public void ValidateToken_Expired_Fails()
    {
        using var generator = CreateJwtGenerator();
        var token = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), "acme", _clock.UtcNow.AddMinutes(-30));

        Assert.Null(generator.ValidateAccessToken(token.Token));
    }

    /// <summary>
    /// BK-A03 (AUD-01): pinning de algoritmos — un token firmado con la MISMA clave RSA pero
    /// OTRO algoritmo (PS256) queda rechazado (sin el pinning, la firma válida con la clave
    /// correcta hacía que se aceptara). El RS256 emitido por el propio generador sigue validando.
    /// </summary>
    [Fact]
    public void ValidateToken_TokenSignedWithDifferentAlgorithm_IsRejected()
    {
        var signingKeyPath = Path.Combine(Path.GetTempPath(), "fixedfy-jwt-tests", Guid.NewGuid().ToString("N") + ".pem");
        using var generator = CreateJwtGenerator(signingKeyPath: signingKeyPath);

        var legitimate = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), "acme", _clock.UtcNow);
        Assert.NotNull(generator.ValidateAccessToken(legitimate.Token));

        var forged = ForgeTokenWithDifferentAlgorithm(signingKeyPath);

        Assert.Null(generator.ValidateAccessToken(forged));
    }

    /// <summary>
    /// BK-01 (AUD-01): ráfaga CONCURRENTE real (24 tareas en paralelo, sin secuenciar) contra el
    /// MISMO bucket — exactamente <c>maxRequests</c> Allow y el resto denegado, y SIN lost
    /// updates: el estado final del bucket contiene exactamente los registros de las peticiones
    /// permitidas (las denegadas no escriben). Con el read-modify-write NO serializado, el
    /// último write descartaba incrementos del resto y se pasaban de la cuota.
    /// </summary>
    [Fact]
    public async Task CheckAsync_ConcurrentBurstOnSameBucket_AllowsExactlyMaxRequestsWithoutLostUpdates()
    {
        const int maxRequests = 3;
        const int concurrency = 24;
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var limiter = CreateRateLimiter(cache);

        var decisions = await Task.WhenAll(Enumerable.Range(0, concurrency)
            .Select(_ => limiter.CheckAsync("burst", maxRequests, TimeSpan.FromMinutes(1))));

        Assert.Equal(maxRequests, decisions.Count(decision => decision.IsAllowed));
        Assert.Equal(concurrency - maxRequests, decisions.Count(decision => !decision.IsAllowed));

        var raw = await cache.GetStringAsync("fixedfy:burst");
        Assert.NotNull(raw);
        var stamps = JsonSerializer.Deserialize<List<long>>(raw!);
        Assert.Equal(maxRequests, stamps!.Count);
    }

    private static string ForgeTokenWithDifferentAlgorithm(string signingKeyPath)
    {
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(signingKeyPath));

        // Misma clave, misma emisor/audiencia, MISMA vigencia: la ÚNICA diferencia es el
        // algoritmo (PS256) — el pinning es lo único que puede rechazarlo.
        var credentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSsaPssSha256);
        var now = DateTime.UtcNow;
        var header = new JwtHeader(credentials);
        var payload = new JwtPayload(
            "Fixedfy",
            "FixedfyApi",
            [new Claim("sub", Guid.NewGuid().ToString()), new Claim("tenant_id", Guid.NewGuid().ToString())],
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(15),
            issuedAt: now);

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload));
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

        var token = generator.GenerateAccessToken(UserId.Create(), Guid.NewGuid(), "acme", issuedAt);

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
        var tokenTenant = Guid.NewGuid(); // Dato del token, no de identidad (D4/ola 2)
        var first = RefreshToken.Create(
            user.Id, tokenTenant, new string('a', 64), null, _clock.UtcNow.AddDays(7), _clock);
        await store.AddAsync(first);
        await store.SaveChangesAsync();

        first.Revoke("Rotated", _clock);
        var second = RefreshToken.Create(
            user.Id, tokenTenant, new string('b', 64), first.TokenHash, _clock.UtcNow.AddDays(7), _clock);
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

        // AUD-05/DB-02: AuditLogs está sujeta al filtro global de tenant (enraizado en el
        // contexto). La escritura no está sujeta al filtro (los INSERT se confirman siempre),
        // pero la lectura exige un contexto con el tenant de la entrada: un contexto sin
        // tenant resuelto (NullTenantContext) NO ve filas ajenas (contrato CR-P1). La entrada
        // lleva el tenant correcto, así que la lectura se hace con ese mismo tenant.
        var entryTenant = Guid.NewGuid();
        var logger = new EfAuditLogger(db);
        await logger.LogAsync(new AuditLogEntry(
            entryTenant, Guid.NewGuid(), "LoginFailed", "User", null, "{\"reason\":\"InvalidCredentials\"}", _clock.UtcNow));

        await using var reader = CreateDbContext(connection, new FakeTenantContext(entryTenant));
        var stored = await reader.AuditLogs.SingleAsync();
        Assert.Equal("LoginFailed", stored.Action);
        Assert.Equal(entryTenant, stored.TenantId);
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

    private JwtTokenGenerator CreateJwtGenerator(int accessTokenMinutes = 15, string? signingKeyPath = null)
        => new(
            Options.Create(new JwtOptions
            {
                Issuer = "Fixedfy",
                Audience = "FixedfyApi",
                KeyId = "test",
                SigningKeyPath = signingKeyPath
                    ?? Path.Combine(Path.GetTempPath(), "fixedfy-jwt-tests", Guid.NewGuid().ToString("N") + ".pem"),
            }),
            Options.Create(new AuthOptions { AccessTokenMinutes = accessTokenMinutes }),
            environmentName: "Development",
            timeProvider: new FixedTimeProvider(_clock.UtcNow));

    private MemoryRateLimiter CreateRateLimiter(IDistributedCache cache) => new(cache, _clock);

    private User CreateUser() => User.Create(
        Email.Create("admin@fixedfy.test").Value,
        PasswordHash.CreateFromHash("hash"),
        _clock).Value;

    private static FixedfyDbContext CreateDbContext(SqliteConnection connection, Fixedfy.Application.Ports.ITenantContext? tenantContext = null)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        var db = new FixedfyDbContext(options, tenantContext ?? NullTenantContext.Instance);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class FakeTenantContext(Guid? tenantId) : Fixedfy.Application.Ports.ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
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
