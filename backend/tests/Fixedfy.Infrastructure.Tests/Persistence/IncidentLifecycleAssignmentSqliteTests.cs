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
/// Tarea 007/T3 offline (AGENTS §4, SQLite sandbox con la MIGRACIÓN real): round-trip de las
/// columnas de ciclo de vida de <c>Incidents</c> — <c>AssignedTo</c> (Guid opaco del VO
/// <c>ActorId</c>, nullable) y <c>AssignedAt</c> (DateTimeOffset nullable, sin backfill) — y la
/// materialización del estado D5 (4 valores legales) CON fail-closed ante un valor desconocido
/// en BD (dato corrupto: <see cref="InvalidOperationException"/>, jamás un estado falso).
/// El round-trip con VOs era el origen de los 11 fails «No suitable constructor 'ActorId'»
/// (columnas añadidas sin conversión declarada); esta batería los cubre con carga real.
/// </summary>
public sealed class IncidentLifecycleAssignmentSqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Creator = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Assignee = Guid.Parse("44444444-4444-4444-4444-444444444444");

    // ---------- Round-trip de la asignación (D7) ----------

    [Fact]
    public async Task Incident_Unassigned_PersistsNullAssignmentColumns()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await CreateAndSaveIncidentAsync(fixture);

        var loaded = await ReloadAsync(fixture, incident.Id);

        Assert.NotNull(loaded);
        Assert.Null(loaded!.AssignedTo);
        Assert.Null(loaded.AssignedAt);
    }

    [Fact]
    public async Task Incident_Assignment_PersistsAndReloadsValueObjects()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var writeContext = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(writeContext);

        var incident = await CreateAndSaveIncidentAsync(fixture);
        var loadedForAssign = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loadedForAssign);

        var assignedAt = FixedNow.AddMinutes(5);
        var assignResult = loadedForAssign!.Assign(
            ActorId.From(Assignee),
            ActorId.From(Creator),
            new TestClock(assignedAt));
        Assert.True(assignResult.IsSuccess);

        await repository.SaveChangesAsync();

        var reloaded = await ReloadAsync(fixture, incident.Id);

        Assert.NotNull(reloaded);
        Assert.Equal(Assignee, reloaded!.AssignedTo!.Value);
        Assert.Equal(assignedAt, reloaded.AssignedAt);
        // La asignación NO cambia el estado (D7) y actualiza el sello de mutación.
        Assert.Equal("Open", reloaded.Status.Value);
        Assert.Equal(assignedAt, reloaded.UpdatedAt);
    }

    // ---------- Materialización del estado D5 (4 valores) ----------

    /// <summary>Las aristas D5 persistidas y recargadas: el conversor materializa los 4 estados
    /// canónicos desde la columna (antes del fix de 007 esto explotaba con «No suitable
    /// constructor» en las columnas nuevas).</summary>
    [Fact]
    public async Task Incident_StatusAllFourLegalValues_PersistAndReload()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await CreateAndSaveIncidentAsync(fixture);
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        // TODA arista se transiciona sobre la raíz cargada POR el contexto que guarda (tracked):
        // la verificación de la persistencia usa un contexto NUEVO (ReloadAsync).
        // Open → InProgress → Resolved → Closed (aristas D5; perfil completo de operador).
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.InProgress, canConfirmClose: true, canReopen: true,
            ActorId.From(Creator), new TestClock(FixedNow.AddMinutes(1))).IsSuccess);
        await repository.SaveChangesAsync();

        Assert.Equal("InProgress", (await ReloadAsync(fixture, incident.Id))!.Status.Value);

        loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.Resolved, true, true,
            ActorId.From(Creator), new TestClock(FixedNow.AddMinutes(2))).IsSuccess);
        await repository.SaveChangesAsync();

        Assert.Equal("Resolved", (await ReloadAsync(fixture, incident.Id))!.Status.Value);

        // Cierre (el Reporter confirma, D2) — terminal.
        loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.Closed, true, true,
            ActorId.From(Creator), new TestClock(FixedNow.AddMinutes(3))).IsSuccess);
        await repository.SaveChangesAsync();

        Assert.Equal("Closed", (await ReloadAsync(fixture, incident.Id))!.Status.Value);
    }

    /// <summary>Reapertura <c>Resolved→Open</c> (D5/D1): arista persistible y materializable.</summary>
    [Fact]
    public async Task Incident_ReopenFromResolved_PersistsAndReloads()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await CreateAndSaveIncidentAsync(fixture);
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        // Cada arista se transiciona sobre la raíz re-cargada por el MISMO repositorio que
        // guarda (tracked); la verificación usa siempre un contexto nuevo.
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Creator), new TestClock(FixedNow.AddMinutes(1))).IsSuccess);
        await repository.SaveChangesAsync();

        loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.Resolved, true, true,
            ActorId.From(Creator), new TestClock(FixedNow.AddMinutes(2))).IsSuccess);
        await repository.SaveChangesAsync();

        Assert.Equal("Resolved", (await ReloadAsync(fixture, incident.Id))!.Status.Value);

        loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.Open, true, true,
            ActorId.From(Creator), new TestClock(FixedNow.AddMinutes(3))).IsSuccess);
        await repository.SaveChangesAsync();

        var reopened = await ReloadAsync(fixture, incident.Id);
        Assert.Equal("Open", reopened!.Status.Value);
    }

    /// <summary>Fail-closed ante dato corrupto: un valor de estado desconocido en BD (fuera de
    /// los 4 canónicos D5) lanza al materializar — jamás se carga silenciosamente como un estado
    /// falso (doc de <c>IncidentConfiguration.ParseStatus</c>).</summary>
    [Fact]
    public async Task Incident_CorruptStatusInDatabase_FailsClosedOnMaterialization()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await CreateAndSaveIncidentAsync(fixture);

        // Corrupción DIRECTA de la columna (simula despliegue/daño fuera de los VOs) con
        // DbCommand parametrizado, agnóstico de proveedor (patrón Pre004RawSchemaSeeder).
        await using (var context = fixture.CreateContext(NullTenantContext.Instance))
        {
            var connection = context.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = """UPDATE "Incidents" SET "Status" = @Status WHERE "Id" = @Id""";
            var status = command.CreateParameter();
            status.ParameterName = "@Status";
            status.Value = "Reopened"; // valor NO canónico
            var id = command.CreateParameter();
            id.ParameterName = "@Id";
            id.Value = incident.Id.Value;
            command.Parameters.Add(status);
            command.Parameters.Add(id);
            await command.ExecuteNonQueryAsync();
        }

        await using var readContext = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(readContext);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA)));

        Assert.Contains("Unknown incident status 'Reopened'", exception.Message, StringComparison.Ordinal);
    }

    // ---------- helpers ----------

    private static async Task<Fixedfy.Domain.Ticketing.Incident> CreateAndSaveIncidentAsync(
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
            ActorId.From(Creator),
            new TestClock(FixedNow)).Value;

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return incident;
    }

    private static async Task<Fixedfy.Domain.Ticketing.Incident?> ReloadAsync(
        LifecycleSqliteFixture fixture,
        IncidentId incidentId)
    {
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);
        return await repository.GetAsync(incidentId, TicketingOrganizationId.From(TenantA));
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
