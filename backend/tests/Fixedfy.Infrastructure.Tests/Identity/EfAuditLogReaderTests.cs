using Fixedfy.Application.Ports;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Identity;

/// <summary>
/// Lector del trail de auditoría propio (spec 004, US-6/H-16/S-02) y persistencia de los
/// metadatos de red en <c>EfAuditLogger</c> (S-02): solo entradas del actor, ventana acotada,
/// orden descendente, IP/UserAgent presentes (históricos → null) y lectura SIN filtro de
/// tenant (exención H1: el export del titular cubre todos sus tenant históricos).
/// </summary>
public sealed class EfAuditLogReaderTests : IDisposable
{
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create();
    private readonly FixedTestClock _clock = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task AuditLogger_PersistsNetworkMetadata_ForNewEntries()
    {
        await using var db = _database.CreateContext();
        var logger = new EfAuditLogger(db);

        var actorId = Guid.NewGuid();
        await logger.LogAsync(new AuditLogEntry(
            TenantId: null,
            ActorId: actorId,
            Action: "TwoFactorActivated",
            Entity: "User",
            EntityId: actorId.ToString(),
            Diff: null,
            OccurredAt: _clock.UtcNow,
            IpAddress: "203.0.113.7",
            UserAgent: "Mozilla/5.0 (test)"));

        var stored = await db.AuditLogs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("203.0.113.7", stored.IpAddress);
        Assert.Equal("Mozilla/5.0 (test)", stored.UserAgent);

        // Entrada SIN contexto de petición (p. ej. tick de retención): null explícito.
        await logger.LogAsync(new AuditLogEntry(
            null, null, "RetentionAnonymized", "User", actorId.ToString(), null, _clock.UtcNow));

        var systemEntry = await db.AuditLogs.IgnoreQueryFilters().SingleAsync(log => log.Action == "RetentionAnonymized");
        Assert.Null(systemEntry.IpAddress);
        Assert.Null(systemEntry.UserAgent);
    }

    [Fact]
    public async Task GetByActor_ReturnsOnlyActorEntries_InDescendingOrder_WithMetadata()
    {
        var (actorId, _) = await SeedAsync();

        await using var db = _database.CreateContext(); // NullTenantContext: la exención H1 hace
        var reader = new EfAuditLogReader(db); // posible leer el trail propio sin tenant resuelto

        var entries = await reader.GetByActorAsync(actorId, _clock.UtcNow.AddDays(-365), _clock.UtcNow);

        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(actorId.ToString(), entry.EntityId));

        // Orden DESCENDENTE por instante (más reciente primero).
        Assert.True(entries[0].OccurredAt >= entries[1].OccurredAt);

        // IP/UA presentes en la entrada nueva; la histórica (pre-S-02) devuelve null.
        Assert.Equal("198.51.100.9", entries[0].IpAddress);
        Assert.Equal("TestAgent/1.0", entries[0].UserAgent);
        Assert.Null(entries[1].IpAddress);
        Assert.Null(entries[1].UserAgent);
    }

    /// <summary>El trail es DEL PROPIO ACTOR: entradas de terceros quedan fuera (auto-contención
    /// del export, plan §5); la ventana excluye lo anterior a 365 días.</summary>
    [Fact]
    public async Task GetByActor_FiltersByActorAndWindow()
    {
        var (actorId, otherActorId) = await SeedAsync();

        await using var db = _database.CreateContext();
        var reader = new EfAuditLogReader(db);

        // Solo 365 días exactos: la entrada del actor con 366 días queda fuera.
        var entries = await reader.GetByActorAsync(actorId, _clock.UtcNow.AddDays(-365), _clock.UtcNow);

        Assert.Equal(2, entries.Count);

        var otherEntries = await reader.GetByActorAsync(otherActorId, _clock.UtcNow.AddDays(-365), _clock.UtcNow);
        Assert.Single(otherEntries);
        Assert.Equal("OtherActorLogin", otherEntries[0].Action);

        // Ventana corta: solo la entrada de hoy.
        var todayOnly = await reader.GetByActorAsync(actorId, _clock.UtcNow.AddHours(-1), _clock.UtcNow);
        Assert.Single(todayOnly);
        Assert.Equal("TwoFactorActivated", todayOnly[0].Action);
    }

    /// <summary>La exención H1 en acción: entradas con tenants DISTINTOS del contexto (o sin
    /// tenant) se leen igual — el filtro global por TenantId NO aplica al export del titular.</summary>
    [Fact]
    public async Task GetByActor_ReadsAcrossTenants_ExemptedPlatformPath()
    {
        var (actorId, _) = await SeedAsync();

        // Contexto con un tenant AJENO: el filtro global (si aplicara) devolvería 0 filas.
        await using var db = _database.CreateContext(new ForeignTenantContext());
        var reader = new EfAuditLogReader(db);

        var entries = await reader.GetByActorAsync(actorId, _clock.UtcNow.AddDays(-365), _clock.UtcNow);

        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public async Task GetByActor_InvertedWindow_Throws()
    {
        await using var db = _database.CreateContext();
        var reader = new EfAuditLogReader(db);

        await Assert.ThrowsAsync<ArgumentException>(() => reader.GetByActorAsync(
            Guid.NewGuid(),
            fromUtc: _clock.UtcNow,
            toUtc: _clock.UtcNow.AddDays(-1)));
    }

    // ---------- helpers ----------

    /// <summary>Tres entradas del actor (hoy, ayer, hace 366 días — histórica sin IP/UA) y una
    /// de OTRO actor en el mismo rango.</summary>
    private async Task<(Guid ActorId, Guid OtherActorId)> SeedAsync()
    {
        await using var db = _database.CreateContext();
        var actorId = Guid.NewGuid();
        var otherActorId = Guid.NewGuid();

        db.AuditLogs.AddRange(
            new AuditLogRecord
            {
                Id = Guid.NewGuid(),
                TenantId = Guid.NewGuid(),
                ActorId = actorId,
                Action = "TwoFactorActivated",
                Entity = "User",
                EntityId = actorId.ToString(),
                Diff = null,
                OccurredAt = _clock.UtcNow,
                IpAddress = "198.51.100.9",
                UserAgent = "TestAgent/1.0",
            },
            new AuditLogRecord
            {
                Id = Guid.NewGuid(),
                TenantId = Guid.NewGuid(),
                ActorId = actorId,
                Action = "LoginFailed",
                Entity = "User",
                EntityId = actorId.ToString(),
                Diff = null,
                OccurredAt = _clock.UtcNow.AddDays(-1),
                // Histórica pre-S-02: columnas NULL (el backfill de la migración no las toca).
                IpAddress = null,
                UserAgent = null,
            },
            new AuditLogRecord
            {
                Id = Guid.NewGuid(),
                TenantId = Guid.NewGuid(),
                ActorId = actorId,
                Action = "AccountCreated",
                Entity = "User",
                EntityId = actorId.ToString(),
                Diff = null,
                OccurredAt = _clock.UtcNow.AddDays(-366), // fuera de la ventana de 365 días
                IpAddress = null,
                UserAgent = null,
            },
            new AuditLogRecord
            {
                Id = Guid.NewGuid(),
                TenantId = Guid.NewGuid(),
                ActorId = otherActorId,
                Action = "OtherActorLogin",
                Entity = "User",
                EntityId = otherActorId.ToString(),
                Diff = null,
                OccurredAt = _clock.UtcNow,
                IpAddress = null,
                UserAgent = null,
            });

        await db.SaveChangesAsync();
        return (actorId, otherActorId);
    }

    private sealed class ForeignTenantContext : ITenantContext
    {
        public Guid? TenantId { get; } = Guid.NewGuid();
    }

    public void Dispose() => _database.Dispose();
}
