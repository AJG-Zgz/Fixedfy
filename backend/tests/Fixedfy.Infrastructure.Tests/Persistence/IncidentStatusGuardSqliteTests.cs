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
/// Tarea 007/T3 offline (SQLite sandbox, migración real): la guardia de estado de la transición
/// (<c>EfIncidentStatusGuard</c>, US-1). Cubre: el camino de ÉXITO (1 fila → <c>true</c>, estado
/// persistido, tracker realineado a <c>Unchanged</c> de modo que un <c>SaveChangesAsync</c>
/// posterior del mismo contexto jamás revierte la transición), el CONFLICTO (0 filas porque la
/// fila ya no está en <paramref name="expectedFrom"/> → <c>false</c>, mutación rechazada
/// DESACOPLADA del tracker: ningún save posterior escribe la transición perdedora) y el
/// fail-closed cross-tenant (contexto de otro tenant pliega el UPDATE condicional a cero filas).
/// La carrera REAL paralela se valida dual-BD en <c>IncidentLifecycleDualDatabaseTests</c>.
/// </summary>
public sealed class IncidentStatusGuardSqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Actor = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---------- Camino de éxito (1 fila) ----------

    [Fact]
    public async Task Guard_Success_PersistsTransition_AndTrackerAlignmentPreventsRevert()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedOpenIncidentAsync(fixture);
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        var repository = new EfIncidentRepository(context);
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);

        var transitionedAt = FixedNow.AddMinutes(1);
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Actor), new TestClock(transitionedAt)).IsSuccess);

        var guard = new EfIncidentStatusGuard(context);
        Assert.True(await guard.SaveWithStatusGuardAsync(loaded, IncidentStatus.Open));

        // Realineación del tracker: original := actual (estado YA persistido) — sin segunda
        // escritura pendiente.
        Assert.Equal(EntityState.Unchanged, context.Entry(loaded).State);

        // Un SaveChangesAsync posterior del MISMO contexto NO revierte el estado.
        await repository.SaveChangesAsync();

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var persisted = await verify.Incidents.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("InProgress", persisted.Status.Value);
        Assert.Equal(transitionedAt, persisted.UpdatedAt);
    }

    // ---------- Conflicto (0 filas) ----------

    /// <summary>Carrera determinista sin paralelismo real: el «ganador» persiste primero la
    /// MISMA arista desde otro contexto; el «perdedor» —que cargó la raíz en Open— queda con
    /// 0 filas (<c>false</c>): nada se persiste, la mutación se DESACOPLA y un save posterior
    /// del contexto perdedor jamás escribe su transición rechazada.</summary>
    [Fact]
    public async Task Guard_ConflictWithParallelTransition_PersistsNothingAndDetachesLoser()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedOpenIncidentAsync(fixture);

        // Contexto del perdedor: carga la raíz (Open) y prepara Open → InProgress.
        await using var loserContext = fixture.CreateContext(new FakeTenantContext(TenantA));
        var loserRepository = new EfIncidentRepository(loserContext);
        var loser = await loserRepository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loser);
        var loserStamp = FixedNow.AddMinutes(3);
        Assert.True(loser!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Actor), new TestClock(loserStamp)).IsSuccess);
        Assert.Equal(EntityState.Modified, loserContext.Entry(loser).State);

        // Contexto del ganador: la MISMA arista gana la carrera y persiste primero.
        await using (var winnerContext = fixture.CreateContext(new FakeTenantContext(TenantA)))
        {
            var winner = await new EfIncidentRepository(winnerContext).GetAsync(
                incident.Id, TicketingOrganizationId.From(TenantA));
            Assert.NotNull(winner);
            var winnerStamp = FixedNow.AddMinutes(1);
            Assert.True(winner!.TransitionTo(
                IncidentStatus.InProgress, true, true,
                ActorId.From(Actor), new TestClock(winnerStamp)).IsSuccess);
            Assert.True(await new EfIncidentStatusGuard(winnerContext)
                .SaveWithStatusGuardAsync(winner, IncidentStatus.Open));
        }

        // El perdedor YA no está en Open (la fila pasó a InProgress): 0 filas → false.
        var guard = new EfIncidentStatusGuard(loserContext);
        Assert.False(await guard.SaveWithStatusGuardAsync(loser, IncidentStatus.Open));

        // Higiene: la mutación rechazada queda DESACOPLADA — ningún save posterior la escribe.
        Assert.Equal(EntityState.Detached, loserContext.Entry(loser).State);
        await loserRepository.SaveChangesAsync();

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var persisted = await verify.Incidents.IgnoreQueryFilters().SingleAsync();
        // Gana la transición del ganador: estado InProgress con SU sello temporal.
        Assert.Equal("InProgress", persisted.Status.Value);
        Assert.Equal(FixedNow.AddMinutes(1), persisted.UpdatedAt);
    }

    /// <summary>La raíz ya no está en el estado de origen ANTES de que llegue el guard (fila
    /// mutada por otra petición a un estado DISTINTO del esperado): <c>false</c> sin persistir.</summary>
    [Fact]
    public async Task Guard_RowInDifferentStatus_ReturnsFalseWithoutWriting()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedOpenIncidentAsync(fixture);
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        var repository = new EfIncidentRepository(context);
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);

        // La fila en BD pasa a InProgress por OTRA petición (viaja por el propio guard).
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Actor), new TestClock(FixedNow.AddMinutes(1))).IsSuccess);
        Assert.True(await new EfIncidentStatusGuard(context).SaveWithStatusGuardAsync(
            loaded, IncidentStatus.Open));
        context.ChangeTracker.Clear();

        // Petición en curso: cargó Open… y ya no lo está. Su arista rechazada (Open → Resolved
        // no es arista; se usa InProgress → Resolved sobre una raíz mutada en curso) NO toca BD.
        var stale = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(stale);
        var staleStamp = FixedNow.AddMinutes(5);
        Assert.True(stale!.TransitionTo(
            IncidentStatus.Resolved, true, true,
            ActorId.From(Actor), new TestClock(staleStamp)).IsSuccess);

        // El estado esperado de la petición era Open (cargó antes de la carrera): 0 filas.
        Assert.False(await new EfIncidentStatusGuard(context).SaveWithStatusGuardAsync(
            stale, IncidentStatus.Open));
        Assert.Equal(EntityState.Detached, context.Entry(stale).State);

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var persisted = await verify.Incidents.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("InProgress", persisted.Status.Value);
        Assert.Equal(FixedNow.AddMinutes(1), persisted.UpdatedAt); // sin mutation del perdedor
    }

    // ---------- Fail-closed cross-tenant (AGENTS §15) ----------

    /// <summary>El guard de un contexto con OTRO tenant resuelto pliega a CERO filas
    /// (filtro global + condición de organización): <c>false</c> y la fila del tenant real
    /// intacta — jamás se transiciona cross-tenant.</summary>
    [Fact]
    public async Task Guard_CrossTenantContext_PliesToZeroRowsAndPersistsNothing()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedOpenIncidentAsync(fixture);
        await using var contextA = fixture.CreateContext(new FakeTenantContext(TenantA));
        var loaded = await new EfIncidentRepository(contextA).GetAsync(
            incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);

        var stamp = FixedNow.AddMinutes(2);
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Actor), new TestClock(stamp)).IsSuccess);

        await using var contextB = fixture.CreateContext(new FakeTenantContext(TenantB));
        Assert.False(await new EfIncidentStatusGuard(contextB).SaveWithStatusGuardAsync(
            loaded, IncidentStatus.Open));

        // Contexto SIN tenant resuelto: también pliega a cero filas (fail-closed, nunca «todas»).
        await using var contextNull = fixture.CreateContext(NullTenantContext.Instance);
        Assert.False(await new EfIncidentStatusGuard(contextNull).SaveWithStatusGuardAsync(
            loaded, IncidentStatus.Open));

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var persisted = await verify.Incidents.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("Open", persisted.Status.Value); // sin mutation cruzada
        Assert.Null(persisted.UpdatedAt);
    }

    // ---------- helpers ----------

    private static async Task<Fixedfy.Domain.Ticketing.Incident> SeedOpenIncidentAsync(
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
            ActorId.From(Actor),
            new TestClock(FixedNow)).Value;

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return incident;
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
