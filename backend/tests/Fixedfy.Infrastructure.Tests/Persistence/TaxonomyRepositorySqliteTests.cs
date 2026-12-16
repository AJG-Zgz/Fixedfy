using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 005/T3 contra motor REAL offline: SQLite (sandbox, AGENTS §4) aplicando la MIGRACIÓN
/// real <c>AddTicketingTaxonomy</c> (el proxy Sqlite de la batería dual-BD de
/// <c>TaxonomyDualDatabaseTests</c>, que valida Postgres/SQL Server en CI). Cubre: round-trip de
/// los VOs, unicidad <c>(OrganizationId, NameKey)</c> insensible a mayúsculas/espacios con
/// TRADUCCIÓN a las excepciones del puerto, discriminación por TIPO de entidad en el save,
/// aislamiento de tenant de los repos y el auditor de taxonomía sobre <c>AuditLogs</c>.
/// </summary>
public sealed class TaxonomyRepositorySqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // ---------- Round-trip de los agregados con VOs ----------

    [Fact]
    public async Task Category_RoundTrip_PreservesValueObjects()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfCategoryRepository(context);

        var category = Category.Create(
            OrganizationId.From(TenantA),
            "  Redes y conectividad  ",
            "  Problemas de red y WiFi  ",
            fixture.Clock).Value;
        await repository.AddAsync(category);
        await repository.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var loaded = await repository.GetAsync(category.Id, OrganizationId.From(TenantA));

        Assert.NotNull(loaded);
        Assert.Equal("Redes y conectividad", loaded.Name.Value);
        Assert.Equal("REDES Y CONECTIVIDAD", loaded.NameKey);
        Assert.Equal("Problemas de red y WiFi", loaded.Description!.Value);
        Assert.True(loaded.IsActive);
        Assert.Equal(FixedNow, loaded.CreatedAt);
        Assert.Null(loaded.UpdatedAt);
    }

    [Fact]
    public async Task Priority_RoundTrip_PreservesValueObjects()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfPriorityRepository(context);

        var priority = Priority.Create(
            OrganizationId.From(TenantA),
            "Crítica",
            4,
            fixture.Clock).Value;
        await repository.AddAsync(priority);
        await repository.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var loaded = await repository.GetAsync(priority.Id, OrganizationId.From(TenantA));

        Assert.NotNull(loaded);
        Assert.Equal("Crítica", loaded.Name.Value);
        Assert.Equal("CRÍTICA", loaded.NameKey);
        Assert.Equal(4, loaded.SortOrder.Value);
        Assert.True(loaded.IsActive);
        Assert.Null(loaded.UpdatedAt);
    }

    // ---------- Unicidad (regla 2) + traducción H13 ----------

    /// <summary>"Software" y " software " comparten NameKey: el índice único rechaza el segundo
    /// y el repo lo traduce a <see cref="CategoryNameConflictException"/> (jamás un 500).</summary>
    [Fact]
    public async Task Category_DuplicateNameKeyDifferentCaseAndSpaces_TranslatesToNameConflict()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfCategoryRepository(context);

        await repository.AddAsync(Category.Create(
            OrganizationId.From(TenantA), "Software", null, fixture.Clock).Value);
        await repository.SaveChangesAsync();

        await repository.AddAsync(Category.Create(
            OrganizationId.From(TenantA), " software ", null, fixture.Clock).Value);

        var exception = await Assert.ThrowsAsync<CategoryNameConflictException>(
            () => repository.SaveChangesAsync());
        Assert.IsType<DbUpdateException>(exception.InnerException);
    }

    [Fact]
    public async Task Priority_DuplicateNameKeyDifferentCase_TranslatesToNameConflict()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfPriorityRepository(context);

        await repository.AddAsync(Priority.Create(
            OrganizationId.From(TenantA), "Alta", 3, fixture.Clock).Value);
        await repository.SaveChangesAsync();

        await repository.AddAsync(Priority.Create(
            OrganizationId.From(TenantA), "alta", 3, fixture.Clock).Value);

        await Assert.ThrowsAsync<PriorityNameConflictException>(
            () => repository.SaveChangesAsync());
    }

    /// <summary>
    /// Discriminación por TIPO de entidad en el save (contrato del puerto): el lote del contexto
    /// compartido contiene un <c>Category</c> legítimo y una <c>Priority</c> en conflicto; el
    /// conflicto es de la tabla de prioridades y así se traduce, aunque el save pase por el repo
    /// de categorías.
    /// </summary>
    [Fact]
    public async Task MixedBatch_PriorityConflict_TranslatesAsPriorityConflict()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var categoryRepository = new EfCategoryRepository(context);
        var priorityRepository = new EfPriorityRepository(context);

        await priorityRepository.AddAsync(Priority.Create(
            OrganizationId.From(TenantA), "Media", 2, fixture.Clock).Value);
        await priorityRepository.SaveChangesAsync();

        // Lote mixto: una categoría legítima + una prioridad que viola SU índice único.
        await categoryRepository.AddAsync(Category.Create(
            OrganizationId.From(TenantA), "Hardware", null, fixture.Clock).Value);
        await priorityRepository.AddAsync(Priority.Create(
            OrganizationId.From(TenantA), "MEDIA", 2, fixture.Clock).Value);

        await Assert.ThrowsAsync<PriorityNameConflictException>(
            () => categoryRepository.SaveChangesAsync());

        // Nada del lote se confirmó (transacción con rollback íntegro) y las altas pendientes
        // quedaron desacopladas: un save limpio posterior no reinserta la categoría rechazada.
        Assert.Equal(0, context.ChangeTracker.Entries().Count(entry => entry.State == EntityState.Added));

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(1, await verify.Priorities.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await verify.Categories.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>La misma pareja <c>(OrganizationId, NameKey)</c> en tenants DISTINTOS es válida:
    /// la unicidad es por tenant (regla 2), no global.</summary>
    [Fact]
    public async Task SameNameKeyInDifferentTenants_BothPersist()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfCategoryRepository(context);

        await repository.AddAsync(Category.Create(
            OrganizationId.From(TenantA), "Software", null, fixture.Clock).Value);
        await repository.AddAsync(Category.Create(
            OrganizationId.From(TenantB), "SOFTWARE", null, fixture.Clock).Value);
        await repository.SaveChangesAsync();

        // Sin contexto de tenant el filtro pliega a cero filas: la verificación del conteo REAL
        // escapa del filtro solo en este test (el conteo por tenant viene en el de aislamiento).
        Assert.Equal(2, await context.Categories.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    [Fact]
    public async Task Repository_TenantA_DoesNotSeeOrCountTenantB()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfCategoryRepository(context);

        var ofTenantB = Category.Create(
            OrganizationId.From(TenantB), "Software", null, fixture.Clock).Value;
        await repository.AddAsync(ofTenantB);
        await repository.SaveChangesAsync();

        // Null si es de otro tenant (idéntico a inexistente: sin oráculo cross-tenant, US-4).
        Assert.Null(await repository.GetAsync(ofTenantB.Id, OrganizationId.From(TenantA)));
        Assert.Null(await repository.GetByNameKeyAsync(OrganizationId.From(TenantA), "SOFTWARE"));
        Assert.Empty(await repository.ListAsync(OrganizationId.From(TenantA)));
        Assert.Equal(0, await repository.CountAsync(OrganizationId.From(TenantA)));

        // El tenant propietario sí lo ve.
        await using var contextB = fixture.CreateContext(new FakeTenantContext(TenantB));
        var repositoryB = new EfCategoryRepository(contextB);
        Assert.NotNull(await repositoryB.GetAsync(ofTenantB.Id, OrganizationId.From(TenantB)));
        Assert.NotNull(await repositoryB.GetByNameKeyAsync(OrganizationId.From(TenantB), "SOFTWARE"));
        Assert.Equal(1, await repositoryB.CountAsync(OrganizationId.From(TenantB)));
    }

    /// <summary>El conteo del límite cuenta ACTIVAS E INACTIVAS (regla 3, US-3).</summary>
    [Fact]
    public async Task Count_IncludesInactiveEntries()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfCategoryRepository(context);

        var category = Category.Create(
            OrganizationId.From(TenantA), "Software", null, fixture.Clock).Value;
        Assert.True(category.Deactivate(fixture.Clock).IsSuccess);

        await repository.AddAsync(category);
        await repository.SaveChangesAsync();

        Assert.Equal(1, await repository.CountAsync(OrganizationId.From(TenantA)));
        // La lista completa (US-2) también la incluye.
        var listed = await repository.ListAsync(OrganizationId.From(TenantA));
        Assert.Single(listed);
        Assert.False(listed[0].IsActive);
    }

    // ---------- Auditoría de taxonomía sobre AuditLogs ----------

    [Fact]
    public async Task TaxonomyAuditLogger_WritesSharedAuditLogsWithoutNetworkMetadata()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var logger = new EfTaxonomyAuditLogger(context);

        await logger.LogAsync(new TaxonomyAuditLogEntry(
            TenantA,
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "CategoryCreated",
            "Category",
            "44444444-4444-4444-4444-444444444444",
            """{"name":"Software"}""",
            FixedNow));

        var record = await context.AuditLogs.SingleAsync();
        Assert.Equal(TenantA, record.TenantId);
        Assert.Equal("CategoryCreated", record.Action);
        Assert.Equal("Category", record.Entity);
        Assert.Equal("44444444-4444-4444-4444-444444444444", record.EntityId);
        Assert.Equal(FixedNow, record.OccurredAt);

        // S-02 no aplica a la taxonomía (no es evento de autenticación): SIEMPRE null.
        Assert.Null(record.IpAddress);
        Assert.Null(record.UserAgent);
    }

    /// <summary>La fila escrita respeta el contrato de aislamiento de AuditLogs (filtro por
    /// TenantId en <c>FixedfyDbContext.OnModelCreating</c>): otro tenant no la lee.</summary>
    [Fact]
    public async Task TaxonomyAuditLog_OtherTenant_DoesNotReadIt()
    {
        await using var fixture = TaxonomySqliteFixture.Create();
        await using (var context = fixture.CreateContext(new FakeTenantContext(TenantA)))
        {
            await new EfTaxonomyAuditLogger(context).LogAsync(new TaxonomyAuditLogEntry(
                TenantA,
                null,
                "TaxonomySeeded",
                "Category",
                null,
                """{"seeded":["Hardware"]}""",
                FixedNow));
        }

        await using var contextB = fixture.CreateContext(new FakeTenantContext(TenantB));
        Assert.Empty(await contextB.AuditLogs.ToListAsync());
    }

    // ---------- fixture ----------

    /// <summary>BD SQLite en memoria con la MIGRACIÓN real aplicada (no EnsureCreated): valida
    /// que <c>AddTicketingTaxonomy</c> sea ejecutable por un motor sin SQL específico.</summary>
    private sealed class TaxonomySqliteFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private bool _migrated;

        private TaxonomySqliteFixture(SqliteConnection connection)
        {
            _connection = connection;
            Clock = new TestClock(FixedNow);
        }

        public TestClock Clock { get; }

        public static TaxonomySqliteFixture Create()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            return new TaxonomySqliteFixture(connection);
        }

        public FixedfyDbContext CreateContext(ITenantContext tenantContext)
        {
            var options = new DbContextOptionsBuilder<FixedfyDbContext>()
                .UseSqlite(_connection)
                .Options;

            var context = new FixedfyDbContext(options, tenantContext);
            if (!_migrated)
            {
                context.Database.Migrate();
                _migrated = true;
            }

            return context;
        }

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
        }
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
