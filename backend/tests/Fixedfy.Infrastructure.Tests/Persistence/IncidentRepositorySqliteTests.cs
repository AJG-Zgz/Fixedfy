using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 006/T3 contra motor REAL offline: SQLite (sandbox, AGENTS §4) aplicando la MIGRACIÓN
/// real <c>AddIncidents</c> (el proxy Sqlite de la batería dual-BD de
/// <c>IncidentDualDatabaseTests</c>, que valida Postgres/SQL Server en CI). Cubre: round-trip de
/// los VOs, el contador atómico (upsert + secuencia 1,2,3), la atomicidad D1 (conflicto del
/// índice único → <see cref="ReferenceConflictException"/> con el incremento DESHECHO por la
/// misma transacción), la unicidad por tenant, el aislamiento de tenant de los repos, la
/// paginación ordenada del fix F-01 (T3b: clave portable Reference DESC ANTES de Skip/Take), el enriquecedor (nombres de taxonomía + email del creador,
/// con cross-tenant sin oráculo), el directorio de usuarios y el auditor sobre
/// <c>AuditLogs</c>.
/// </summary>
public sealed class IncidentRepositorySqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Actor = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---------- Round-trip del agregado con VOs ----------

    [Fact]
    public async Task Incident_RoundTrip_PreservesValueObjects()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        var incident = CreateIncident(TenantA, "INC-000001", "  Impresora atascada  ");
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));

        Assert.NotNull(loaded);
        Assert.Equal("INC-000001", loaded!.Reference.Value);
        Assert.Equal("Impresora atascada", loaded.Title.Value);
        Assert.Equal("La impresora de recepción se atasca con cada trabajo.", loaded.DescriptionMarkdown.Value);
        Assert.Equal("Open", loaded.Status.Value); // D5: estado único Open (006)
        Assert.Equal(incident.CategoryId, loaded.CategoryId);
        Assert.Equal(incident.PriorityId, loaded.PriorityId);
        Assert.Equal(Actor, loaded.CreatedBy.Value);
        Assert.Equal(FixedNow, loaded.CreatedAt);
        Assert.Null(loaded.UpdatedAt);
    }

    // ---------- Contador atómico (D1) ----------

    [Fact]
    public async Task ReferenceCounter_GetLastNumber_WithoutRow_ReturnsZero()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var counter = new EfReferenceCounter(context);

        Assert.Equal(0, await counter.GetLastNumberAsync(TicketingOrganizationId.From(TenantA)));
    }

    [Fact]
    public async Task ReferenceCounter_UpsertThenSequence_ReservesConsecutiveNumbers()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var counter = new EfReferenceCounter(context);
        var repository = new EfIncidentRepository(context);
        var organization = TicketingOrganizationId.From(TenantA);

        // Primer incidente del tenant: upsert → 1 YA reservado (contrato del puerto)...
        Assert.Equal(1, await counter.TryIncrementAsync(organization));
        // ...y el flujo completa el commit con el SaveChangesAsync del repositorio de incidentes.
        await repository.SaveChangesAsync();

        // Secuencia consecutiva 2, 3 (el valor devuelto es el número RESERVADO).
        Assert.Equal(2, await counter.TryIncrementAsync(organization));
        await repository.SaveChangesAsync();
        Assert.Equal(3, await counter.TryIncrementAsync(organization));
        await repository.SaveChangesAsync();

        Assert.Equal(3, await counter.GetLastNumberAsync(organization));
    }

    /// <summary>Atomicidad D1: el conflicto del índice único revienta el save y la MISMA
    /// transacción deshace el incremento — nunca queda un número consumido sin incidente.</summary>
    [Fact]
    public async Task Incident_DuplicateReference_TranslatesToConflict_AndRollsBackCounter()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);
        var counter = new EfReferenceCounter(context);
        var organization = TicketingOrganizationId.From(TenantA);

        // Flujo de creación: incremento atómico (abre transacción) + insert de la víctima...
        var reserved = await counter.TryIncrementAsync(organization);
        Assert.Equal(1, reserved);
        var next = Reference.Next(reserved!.Value - 1).Value;
        await repository.AddAsync(CreateIncident(TenantA, next.Value, "Primera"));
        await repository.SaveChangesAsync();
        context.ChangeTracker.Clear();

        // ...y un segundo flujo con la MISMA referencia (simula la carrera que el contador no
        // pudo evitar): el índice único deshace la transacción COMPLETA, incluido el incremento.
        var secondReserved = await counter.TryIncrementAsync(organization);
        Assert.Equal(2, secondReserved);
        await repository.AddAsync(CreateIncident(TenantA, "INC-000001", "Copia de la carrera"));

        var exception = await Assert.ThrowsAsync<ReferenceConflictException>(
            () => repository.SaveChangesAsync());
        Assert.IsType<DbUpdateException>(exception.InnerException);

        // Nada del lote quedó pendiente (transacción con rollback íntegro + desacople de altas).
        Assert.Equal(0, context.ChangeTracker.Entries().Count(entry => entry.State == EntityState.Added));

        // El incremento del contador se deshizo con la transacción (contrato del puerto).
        Assert.Equal(1, await counter.GetLastNumberAsync(organization));

        // El flujo de reintento de Application funciona sobre el contexto limpio: nuevo número.
        var retry = await counter.TryIncrementAsync(organization);
        Assert.Equal(2, retry);
        await repository.AddAsync(CreateIncident(TenantA, Reference.Next(retry!.Value - 1).Value.Value, "Reintento"));
        await repository.SaveChangesAsync();

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(2, await verify.Incidents.IgnoreQueryFilters().CountAsync());
        Assert.Equal(2, (await verify.ReferenceCounters.IgnoreQueryFilters().SingleAsync()).LastNumber);
    }

    /// <summary>La misma pareja <c>(OrganizationId, Reference)</c> en tenants DISTINTOS es
    /// válida: la unicidad es por tenant (regla 2, D1), no global.</summary>
    [Fact]
    public async Task SameReferenceInDifferentTenants_BothPersist()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        await repository.AddAsync(CreateIncident(TenantA, "INC-000001", "De A"));
        await repository.AddAsync(CreateIncident(TenantB, "INC-000001", "De B"));
        await repository.SaveChangesAsync();

        // Sin contexto de tenant el filtro pliega a cero filas: la verificación del conteo REAL
        // escapa del filtro solo en este test (el conteo por tenant viene en el de aislamiento).
        Assert.Equal(2, await context.Incidents.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    [Fact]
    public async Task Repository_TenantA_DoesNotSeeOrCountTenantB()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        var ofTenantB = CreateIncident(TenantB, "INC-000001", "De B");
        await repository.AddAsync(ofTenantB);
        await repository.SaveChangesAsync();

        // Null si es de otro tenant (idéntico a inexistente: sin oráculo cross-tenant, US-3).
        Assert.Null(await repository.GetAsync(ofTenantB.Id, TicketingOrganizationId.From(TenantA)));
        Assert.Equal(0, await repository.CountAsync(TicketingOrganizationId.From(TenantA)));
        Assert.Empty(await repository.ListPagedAsync(TicketingOrganizationId.From(TenantA), 1, 20));

        // El tenant propietario sí lo ve.
        await using var contextB = fixture.CreateContext(new FakeTenantContext(TenantB));
        var repositoryB = new EfIncidentRepository(contextB);
        Assert.NotNull(await repositoryB.GetAsync(ofTenantB.Id, TicketingOrganizationId.From(TenantB)));
        Assert.Equal(1, await repositoryB.CountAsync(TicketingOrganizationId.From(TenantB)));
        Assert.Single(await repositoryB.ListPagedAsync(TicketingOrganizationId.From(TenantB), 1, 20));
    }

    /// <summary>
    /// F-01 (T3b): el repo ordena ANTES de <c>Skip</c>/<c>Take</c> por la clave portable
    /// <c>Reference</c> DESC (el <c>ORDER BY</c> sobre <c>DateTimeOffset</c> no es traducible en
    /// SQLite — motor sandbox — y la estrategia es la del precedente
    /// <c>EfOrganizationRepository.ListMembersAsync</c>; ver doc de
    /// <c>EfIncidentRepository.ListPagedAsync</c>), de modo que la pertenencia de página NO
    /// depende del orden físico del motor. Con 3 incidencias de CreatedAt CRECIENTE (insertadas
    /// 1→2→3, reloj coherente con el contador) y pageSize 2: página 1 = [INC-000003, INC-000002],
    /// página 2 = [INC-000001], ventanas disjuntas y total íntegro del tenant.
    /// </summary>
    [Fact]
    public async Task ListPaged_MultiPage_ReturnsNewestFirstAcrossPages()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        var organization = TicketingOrganizationId.From(TenantA);
        await repository.AddAsync(CreateIncidentAt(TenantA, "INC-000001", "Una", FixedNow));
        await repository.AddAsync(CreateIncidentAt(TenantA, "INC-000002", "Dos", FixedNow.AddTicks(1)));
        await repository.AddAsync(CreateIncidentAt(TenantA, "INC-000003", "Tres", FixedNow.AddTicks(2)));
        await repository.SaveChangesAsync();

        var firstPage = await repository.ListPagedAsync(organization, 1, 2);
        var secondPage = await repository.ListPagedAsync(organization, 2, 2);

        Assert.Equal(new[] { "INC-000003", "INC-000002" }, firstPage.Select(incident => incident.Reference.Value).ToArray());
        Assert.Equal(new[] { "INC-000001" }, secondPage.Select(incident => incident.Reference.Value).ToArray());

        // Sin solapamiento (ventanas disjuntas) y con el total del tenant correcto.
        Assert.Equal(3, firstPage.Concat(secondPage).Select(incident => incident.Id.Value).Distinct().Count());
        Assert.Equal(3, await repository.CountAsync(organization));
    }

    /// <summary>Orden por <c>Reference</c> DESC (T3b, clave SQL portable): CreatedAt IDENTICO en
    /// las tres filas (colisión de reloj) → la página sale [INC-000003, INC-000002], el MISMO
    /// orden que Application (T2) aplica en memoria con desempate ordinal — coherencia SQL/memoria
    /// sin empates (índice único).</summary>
    [Fact]
    public async Task ListPaged_SameCreatedAt_TiebreaksByReferenceDescending()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        var organization = TicketingOrganizationId.From(TenantA);
        await repository.AddAsync(CreateIncidentAt(TenantA, "INC-000001", "Una", FixedNow));
        await repository.AddAsync(CreateIncidentAt(TenantA, "INC-000002", "Dos", FixedNow));
        await repository.AddAsync(CreateIncidentAt(TenantA, "INC-000003", "Tres", FixedNow));
        await repository.SaveChangesAsync();

        var firstPage = await repository.ListPagedAsync(organization, 1, 2);

        Assert.Equal(
            new[] { "INC-000003", "INC-000002" },
            firstPage.Select(incident => incident.Reference.Value).ToArray());
    }

    // ---------- Enriquecimiento (D6/D8) ----------

    [Fact]
    public async Task Enricher_ResolvesTaxonomyNamesAndCreatorEmail_WithinTenant()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        var (tenant, context, email) = await SeedTenantWithDataAsync(fixture, "reporter@fixedfy.test");
        try
        {
            var incident = await context.Incidents.SingleAsync();
            var enrichment = await new EfIncidentReadEnricher(context)
                .EnrichAsync(TicketingOrganizationId.From(tenant), [incident]);

            Assert.Equal("Redes y conectividad", enrichment.CategoryNames[incident.CategoryId.Value]);
            Assert.Equal("Crítica", enrichment.PriorityNames[incident.PriorityId.Value]);
            Assert.Equal(email, enrichment.UserEmails[incident.CreatedBy.Value]);
        }
        finally
        {
            await context.DisposeAsync();
        }
    }

    /// <summary>Ids de OTRO tenant (o huérfanos) NO se resuelven: sin oráculo cross-tenant,
    /// Application muestra cadena vacía (contrato del puerto).</summary>
    [Fact]
    public async Task Enricher_CrossTenantIds_AreNotResolved()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        var (_, contextB, _) = await SeedTenantWithDataAsync(fixture, "reporter-b@fixedfy.test");
        try
        {
            await using var contextA = fixture.CreateContext(new FakeTenantContext(TenantA));
            var incidentOfB = await contextB.Incidents.IgnoreQueryFilters().SingleAsync();

            var enrichment = await new EfIncidentReadEnricher(contextA)
                .EnrichAsync(TicketingOrganizationId.From(TenantA), [incidentOfB]);

            Assert.Empty(enrichment.CategoryNames);
            Assert.Empty(enrichment.PriorityNames);
            Assert.Empty(enrichment.UserEmails);
        }
        finally
        {
            await contextB.DisposeAsync();
        }
    }

    [Fact]
    public async Task Enricher_EmptyBatch_ReturnsEmptyDictionariesWithoutQueries()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        var enrichment = await new EfIncidentReadEnricher(context)
            .EnrichAsync(TicketingOrganizationId.From(TenantA), []);

        Assert.Empty(enrichment.CategoryNames);
        Assert.Empty(enrichment.PriorityNames);
        Assert.Empty(enrichment.UserEmails);
    }

    // ---------- Directorio de usuarios (IUserDirectory) ----------

    [Fact]
    public async Task UserDirectory_ResolvesEmailWithinTenant_AndHidesOtherTenants()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        var (tenantA, contextA, _) = await SeedTenantWithDataAsync(fixture, "reporter-a@fixedfy.test");
        var (tenantB, contextB, emailB) = await SeedTenantWithDataAsync(fixture, "reporter-b@fixedfy.test");
        try
        {
            var incidentOfA = await contextA.Incidents.SingleAsync();
            var incidentOfB = await contextB.Incidents.SingleAsync();
            var directory = new EfUserDirectory(contextA);

            // El email del creador de A se resuelve dentro del tenant.
            Assert.Equal(
                "reporter-a@fixedfy.test",
                await directory.GetEmailAsync(incidentOfA.CreatedBy.Value, tenantA));

            // Un usuario de B es indistinguible de uno inexistente para A (sin oráculo, §15).
            Assert.Null(await directory.GetEmailAsync(incidentOfB.CreatedBy.Value, tenantA));
            Assert.Null(await directory.GetEmailAsync(Guid.NewGuid(), tenantA));

            // Pedir el email de B a través del CONTEXTO de A también devuelve null: la doble
            // barrera (filtro global del contexto + parámetro org) nunca cruza tenants
            // (fail-closed; el Api solo resuelve dentro de SU tenant).
            Assert.Null(await directory.GetEmailAsync(incidentOfB.CreatedBy.Value, tenantB));

            // El tenant propietario (su PROPIO contexto) sí lo resuelve.
            Assert.Equal(
                emailB,
                await new EfUserDirectory(contextB).GetEmailAsync(incidentOfB.CreatedBy.Value, tenantB));
        }
        finally
        {
            await contextA.DisposeAsync();
            await contextB.DisposeAsync();
        }
    }

    // ---------- Auditoría de incidencias sobre AuditLogs ----------

    [Fact]
    public async Task IncidentAuditLogger_WritesSharedAuditLogsWithoutNetworkMetadata()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var logger = new EfIncidentAuditLogger(context);

        await logger.LogAsync(new IncidentAuditLogEntry(
            TenantA,
            Actor,
            "IncidentCreated",
            "Incident",
            "44444444-4444-4444-4444-444444444444",
            """{"reference":"INC-000001","title":"Impresora atascada"}""",
            FixedNow));

        var record = await context.AuditLogs.SingleAsync();
        Assert.Equal(TenantA, record.TenantId);
        Assert.Equal("IncidentCreated", record.Action);
        Assert.Equal("Incident", record.Entity);
        Assert.Equal("44444444-4444-4444-4444-444444444444", record.EntityId);
        Assert.Equal(FixedNow, record.OccurredAt);

        // S-02 no aplica a las incidencias (no son evento de autenticación): SIEMPRE null.
        Assert.Null(record.IpAddress);
        Assert.Null(record.UserAgent);
    }

    /// <summary>La fila escrita respeta el contrato de aislamiento de AuditLogs (filtro por
    /// TenantId en <c>FixedfyDbContext.OnModelCreating</c>): otro tenant no la lee.</summary>
    [Fact]
    public async Task IncidentAuditLog_OtherTenant_DoesNotReadIt()
    {
        await using var fixture = IncidentSqliteFixture.Create();
        await using (var context = fixture.CreateContext(new FakeTenantContext(TenantA)))
        {
            await new EfIncidentAuditLogger(context).LogAsync(new IncidentAuditLogEntry(
                TenantA,
                Actor,
                "IncidentCreateFailed",
                "Incident",
                null,
                """{"failureReason":"Incident.InvalidCategory"}""",
                FixedNow));
        }

        await using var contextB = fixture.CreateContext(new FakeTenantContext(TenantB));
        Assert.Empty(await contextB.AuditLogs.ToListAsync());
    }

    // ---------- helpers ----------

    /// <summary>Crea un incidente por Domain (fábrica real T1) con reloj fijo.</summary>
    private static Fixedfy.Domain.Ticketing.Incident CreateIncident(Guid organizationId, string reference, string title)
        => CreateIncidentAt(organizationId, reference, title, FixedNow);

    /// <summary>Variante con reloj inyectable: simula CreatedAt distintos (o la misma marca para
    /// probar el desempate del F-01).</summary>
    private static Fixedfy.Domain.Ticketing.Incident CreateIncidentAt(
        Guid organizationId, string reference, string title, DateTimeOffset createdAt)
        => Incident.Create(
            TicketingOrganizationId.From(organizationId),
            reference,
            title,
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Actor),
            new TestClock(createdAt)).Value;

    /// <summary>
    /// Siembra un tenant REAL: organización (003, el id de la organización ES el tenant que
    /// activa los filtros globales), taxonomía (005), usuario con membership activa y UN
    /// incidente que los referencia. Devuelve el id de la organización sembrada, un contexto
    /// CON ESE tenant resuelto (listo para consultas filtradas) y el email sembrado.
    /// </summary>
    private static async Task<(Guid TenantId, FixedfyDbContext Context, string Email)> SeedTenantWithDataAsync(
        IncidentSqliteFixture fixture,
        string email)
    {
        // El seed usa un contexto SIN tenant resuelto: las altas no necesitan filtros y el id
        // de la organización (aleatorio) es el que activará los filtros en el contexto final.
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);

        var organization = Organization.Provision(
            $"Org sembrada", $"org-{Guid.NewGuid():N}", null, new TestClock(FixedNow)).Value;
        var tenant = organization.Id.Value;

        var category = Category.Create(
            TicketingOrganizationId.From(tenant), "Redes y conectividad", null, new TestClock(FixedNow)).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(tenant), "Crítica", 4, new TestClock(FixedNow)).Value;

        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            new TestClock(FixedNow)).Value;
        Assert.True(organization.AddMembership(
            user.Id,
            Role.Reporter,
            MembershipStatus.Active,
            passwordChangeRequired: false,
            new TestClock(FixedNow)).IsSuccess);

        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        seedContext.Users.Add(user);
        seedContext.Organizations.Add(organization);
        await seedContext.SaveChangesAsync();

        var incident = Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(user.Id.Value),
            new TestClock(FixedNow)).Value;
        await new EfIncidentRepository(seedContext).AddAsync(incident);
        await new EfIncidentRepository(seedContext).SaveChangesAsync();

        // Contexto de consulta con el tenant REAL sembrado (el filtro global exige coincidencia).
        var queryContext = fixture.CreateContext(new FakeTenantContext(tenant));
        return (tenant, queryContext, email);
    }

    /// <summary>BD SQLite en memoria con la MIGRACIÓN real aplicada (no EnsureCreated): valida
    /// que <c>AddIncidents</c> sea ejecutable por un motor sin SQL específico.</summary>
    private sealed class IncidentSqliteFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private bool _migrated;

        private IncidentSqliteFixture(SqliteConnection connection) => _connection = connection;

        public static IncidentSqliteFixture Create()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            return new IncidentSqliteFixture(connection);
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

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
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
