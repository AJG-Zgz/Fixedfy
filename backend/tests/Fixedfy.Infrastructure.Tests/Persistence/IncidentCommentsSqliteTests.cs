using Fixedfy.Application.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 007/T3 offline (SQLite sandbox, migración real): la conversación de la raíz —
/// entidad hija <see cref="IncidentComment"/> mapeada STANDALONE sin relación EF ni FK
/// (integridad lógica, plan §4). Cubre: persistencia vía raíz (<c>Incident.AddComment</c> →
/// <c>EfIncidentRepository.SaveChangesAsync</c>) con el ESTAMPADO de las sombras de enlace
/// (<c>IncidentId</c>/<c>OrganizationId</c> SIEMPRE desde la raíz propietaria del tenant —
/// AGENTS §15), la re-carga vía <c>GetAsync</c> (hidratación de la colección privada
/// <c>_comments</c>), el orden temporal (CreatedAt asc con desempate ordinal por Id), el
/// round-trip de <c>IsInternal</c> y el aislamiento cross-tenant del filtro global de la
/// entidad (propiedad shadow de tenant, filtro declarado en <c>FixedfyDbContext</c>).
/// </summary>
public sealed class IncidentCommentsSqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Reporter = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Agent = Guid.Parse("44444444-4444-4444-4444-444444444444");

    // ---------- Persistencia vía raíz + estampado de sombras ----------

    [Fact]
    public async Task AddComment_ViaRoot_PersistsWithShadowsStampedFromOwningRoot()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, tenant) = await SeedIncidentWithCommentsAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));

        // Lectura RAW del modelo EF con las sombras resueltas (las columnas físicas existen).
        // El ORDER BY sobre DateTimeOffset no es traducible por el proveedor SQLite (motor
        // sandbox): se materializa y se ordena EN MEMORIA (mismo precedente del repositorio).
        var rows = (await context.IncidentComments
                .IgnoreQueryFilters()
                .ToListAsync())
            .OrderBy(comment => comment.CreatedAt)
            .ToList();

        Assert.Equal(2, rows.Count);
        foreach (var comment in rows)
        {
            var entry = context.Entry(comment);
            // Estampado SIEMPRE desde la raíz propietaria (jamás de datos externos, §15).
            Assert.Equal(incidentId.Value, entry.Property<Guid>("IncidentId").CurrentValue);
            Assert.Equal(tenant, entry.Property<Guid>("OrganizationId").CurrentValue);
        }

        var first = rows[0];
        var second = rows[1];
        Assert.Equal("Primer comentario público", first.Body.Value);
        Assert.False(first.IsInternal);
        Assert.Equal(Reporter, first.AuthorId.Value);
        Assert.Equal("Nota interna del agente", second.Body.Value);
        Assert.True(second.IsInternal);
        Assert.Equal(Agent, second.AuthorId.Value);
    }

    // ---------- Re-carga vía GetAsync (hidratación de la raíz) ----------

    [Fact]
    public async Task GetAsync_ReloadsConversation_InCreatedAtAscendingOrder()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, tenant) = await SeedIncidentWithCommentsAsync(fixture, TenantA);

        var reloaded = await LoadIncidentAsync(fixture, tenant, incidentId);

        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded!.Comments.Count);

        // Orden temporal ASC: el comentario más antiguo primero (US-4).
        Assert.Equal(
            new[] { FixedNow, FixedNow.AddMinutes(1) },
            reloaded.Comments.Select(comment => comment.CreatedAt).ToArray());
        Assert.Equal(
            new[] { "Primer comentario público", "Nota interna del agente" },
            reloaded.Comments.Select(comment => comment.Body.Value).ToArray());
        Assert.Equal(
            new[] { false, true },
            reloaded.Comments.Select(comment => comment.IsInternal).ToArray());
    }

    /// <summary>Colisión de reloj (CreatedAt idéntico): el desempate es ordinal por Id
    /// (determinista, independiente del motor) — el mismo orden que aplica GetAsync en memoria.</summary>
    [Fact]
    public async Task GetAsync_SameCreatedAtComments_TiebreaksByIdOrdinal()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        // El contexto del repositorio lleva el tenant RESUELTO: el filtro global de la
        // convención con contexto sin tenant pliega a cero filas (fail-closed) y GetAsync
        // devolvería null aunque la raíz exista (aislamiento, AGENTS §3).
        await using var seedContext = fixture.CreateContext(new FakeTenantContext(TenantA));

        // El comentario entra por la raíz CARGADA del contexto de guardado (tracked): la
        // conversación solo crece vía raíz y las altas las estampa el repositorio al guardar.
        var repository = new EfIncidentRepository(seedContext);
        var incident = await repository.GetAsync(
            (await SeedIncidentAsync(fixture)).Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(incident);

        var sameStamp = FixedNow;
        Assert.True(incident!.AddComment(ActorId.From(Reporter), "Uno", isInternal: false, new TestClock(sameStamp)).IsSuccess);
        Assert.True(incident.AddComment(ActorId.From(Agent), "Dos", isInternal: false, new TestClock(sameStamp)).IsSuccess);

        await repository.SaveChangesAsync();

        var reloaded = await LoadIncidentAsync(fixture, TenantA, incident.Id);

        Assert.NotNull(reloaded);
        // Ambos comentarios comparten CreatedAt: el orden visible es el del desempate por Id
        // (comparación ordinal de Guids, determinista).
        var expected = reloaded!.Comments
            .OrderBy(comment => comment.Id.Value)
            .Select(comment => comment.Body.Value)
            .ToArray();
        Assert.Equal(2, expected.Length);
        Assert.Equal(expected, reloaded.Comments.Select(comment => comment.Body.Value).ToArray());
    }

    [Fact]
    public async Task GetAsync_IncidentWithoutComments_ReturnsEmptyConversation()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedIncidentAsync(fixture);

        var reloaded = await LoadIncidentAsync(fixture, TenantA, incident.Id);

        Assert.NotNull(reloaded);
        Assert.Empty(reloaded!.Comments);
    }

    /// <summary>DB-005 (spec 017): doble <c>GetAsync</c> de la MISMA raíz en el MISMO scope
    /// (contexto compartido por petición). La segunda lectura re-lee las hijas persistidas
    /// (tracked, mismas instancias) y las hidrataría OTRA VEZ en <c>_comments</c> (colección
    /// privada que no es navegación EF: nada la sincroniza por identidad); el dedup por Id del
    /// <c>Hydrate</c> evita que la proyección del detalle duplique filas idénticas.</summary>
    [Fact]
    public async Task GetAsync_TwiceInSameScope_DoesNotDuplicateHydratedComments()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, tenant) = await SeedIncidentWithCommentsAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));
        var repository = new EfIncidentRepository(context);

        var first = await repository.GetAsync(incidentId, TicketingOrganizationId.From(tenant));
        Assert.NotNull(first);
        Assert.Equal(2, first!.Comments.Count);

        var second = await repository.GetAsync(incidentId, TicketingOrganizationId.From(tenant));

        // Identity map: la raíz ya estaba tracked (misma instancia) y la conversación NO crece.
        Assert.Same(first, second);
        Assert.Equal(2, second!.Comments.Count);
        Assert.Equal(2, second.Comments.Select(comment => comment.Id.Value).Distinct().Count());
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    /// <summary>El filtro global de la entidad hija (propiedad SHADOW de tenant) acota TODA
    /// lectura: con el contexto del tenant A, los comentarios de B son invisibles (cero filas,
    /// jamás «todas»); el dueño los ve. <see langword="null"/> de raíz ajena vía GetAsync.</summary>
    [Fact]
    public async Task Comments_CrossTenant_AreInvisibleWithoutOracle()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentOfB, tenantB) = await SeedIncidentWithCommentsAsync(fixture, TenantB);

        // Contexto del tenant A: el filtro global de IncidentComments pliega a cero filas.
        await using var contextA = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Empty(await contextA.IncidentComments.ToListAsync());

        // El repositorio de A NO ve la raíz de B (misma respuesta que inexistente: sin oráculo).
        Assert.Null(await new EfIncidentRepository(contextA).GetAsync(
            incidentOfB, TicketingOrganizationId.From(TenantA)));

        // El contexto del dueño (B) sí ve su conversación.
        await using var contextB = fixture.CreateContext(new FakeTenantContext(tenantB));
        var repositoryB = new EfIncidentRepository(contextB);
        var loaded = await repositoryB.GetAsync(
            incidentOfB, TicketingOrganizationId.From(tenantB));

        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Comments.Count);

        // Barrera doble: el contexto de B con el parámetro de A tampoco cruza (fail-closed).
        Assert.Null(await repositoryB.GetAsync(
            incidentOfB, TicketingOrganizationId.From(TenantA)));
    }

    /// <summary>Segundo commit del mismo contexto: las hijas ya trackeadas (Unchanged) NO se
    /// re-alta (sin duplicados) y las NUEVAS creadas tras la carga sí entran estampadas.</summary>
    [Fact]
    public async Task SaveChanges_Twice_DoesNotDuplicatePersistedComments()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        var incident = await SeedIncidentAsync(fixture);
        var repository = new EfIncidentRepository(context);

        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);
        Assert.True(loaded!.AddComment(
            ActorId.From(Agent), "Posterior a la carga", isInternal: false,
            new TestClock(FixedNow.AddMinutes(9))).IsSuccess);

        await repository.SaveChangesAsync();
        await repository.SaveChangesAsync(); // segundo commit del MISMO contexto (higiene)

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(1, await verify.IncidentComments.IgnoreQueryFilters().CountAsync());
    }

    // ---------- helpers ----------

    private static async Task<Fixedfy.Domain.Ticketing.Incident> SeedIncidentAsync(
        LifecycleSqliteFixture fixture)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);

        var category = Category.Create(
            TicketingOrganizationId.From(TenantA), "Redes", null, new TestClock(FixedNow)).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(TenantA), "Crítica", 4, new TestClock(FixedNow)).Value;
        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        await seedContext.SaveChangesAsync();

        var incident = Incident.Create(
            TicketingOrganizationId.From(TenantA),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(Reporter),
            new TestClock(FixedNow)).Value;

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return incident;
    }

    /// <summary>Siembra un incidente en el tenant dado con DOS comentarios (público en
    /// <paramref name="tenant"/>'s reporter, interno en Agent) persistidos vía raíz.</summary>
    private static async Task<(IncidentId IncidentId, Guid Tenant)>
        SeedIncidentWithCommentsAsync(LifecycleSqliteFixture fixture, Guid tenant)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);

        var category = Category.Create(
            TicketingOrganizationId.From(tenant), "Redes", null, new TestClock(FixedNow)).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(tenant), "Crítica", 4, new TestClock(FixedNow)).Value;
        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        await seedContext.SaveChangesAsync();

        var incident = Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(Reporter),
            new TestClock(FixedNow)).Value;

        Assert.True(incident.AddComment(
            ActorId.From(Reporter), "Primer comentario público", isInternal: false,
            new TestClock(FixedNow)).IsSuccess);
        Assert.True(incident.AddComment(
            ActorId.From(Agent), "Nota interna del agente", isInternal: true,
            new TestClock(FixedNow.AddMinutes(1))).IsSuccess);

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return (incident.Id, tenant);
    }

    private static async Task<Fixedfy.Domain.Ticketing.Incident?> LoadIncidentAsync(
        LifecycleSqliteFixture fixture,
        Guid tenant,
        IncidentId incidentId)
    {
        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));
        return await new EfIncidentRepository(context).GetAsync(
            incidentId, TicketingOrganizationId.From(tenant));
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
