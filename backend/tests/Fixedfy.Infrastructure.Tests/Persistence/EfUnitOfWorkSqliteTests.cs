using Fixedfy.Application.Persistence;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// T2 (spec 016, D2/D3): contrato del <see cref="EfUnitOfWork"/> sobre el contexto scoped —
/// commit normal (pipeline compartido: estampado de hijas + <see cref="TenantWriteInterceptor"/>
/// + traducción de unicidad + commit de la transacción ambiente), guard fail-closed del commit
/// normal con un <see cref="ITransactionScope"/> abierto sin consumir, y las tres formas de
/// consumir el scope (commit / rollback / dispose sin consumir = rollback). Motor sandbox SQLite.
/// </summary>
public sealed class EfUnitOfWorkSqliteTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Reloj sin estado de producción (patrón de 005: instancia nueva, sin DI en el test).</summary>
    private static readonly SystemDateTimeProvider Clock = new();

    // ---------- Commit normal (flavor de 006: contador abre transacción ambiente) ----------

    /// <summary>US-1/US-3: el commit del UoW vacía el contexto compartido y confirma la
    /// transacción ambiente que abrió el contador — incremento e insert van JUNTOS.</summary>
    [Fact]
    public async Task CommitAsync_ConfirmsAmbientTransactionOpenedByCounter()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfReferenceCounter(context);
        var repository = new EfIncidentRepository(context);

        var reserved = await counter.TryIncrementAsync(TicketingOrganizationId.From(TenantA)); // abre transacción ambiente
        Assert.Equal(1, reserved);

        var incident = CreateIncident(TenantA, Reference.Next(reserved!.Value - 1).Value.Value, "Incidencia de referencia");
        await repository.AddAsync(incident);

        await unitOfWork.CommitAsync(); // save + commit de la transacción ambiente

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(1, await verify.Incidents.CountAsync());
        Assert.Equal(1, (await verify.ReferenceCounters.SingleAsync()).LastNumber);
    }

    /// <summary>Regla 2 (traducción de unicidad en el commit del UoW): el índice único
    /// <c>(OrganizationId, Reference)</c> revienta el save, la transacción COMPLETA — incluido el
    /// incremento del contador — se deshace y el conflicto se traduce a
    /// <see cref="ReferenceConflictException"/> para que el handler reintente.</summary>
    [Fact]
    public async Task CommitAsync_DuplicateReference_TranslatesToConflict_AndRollsBackCounter()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfReferenceCounter(context);
        var repository = new EfIncidentRepository(context);
        var organization = TicketingOrganizationId.From(TenantA);

        var reserved = await counter.TryIncrementAsync(organization);
        await repository.AddAsync(CreateIncident(TenantA, Reference.Next(reserved!.Value - 1).Value.Value, "Primera"));
        await unitOfWork.CommitAsync();

        // Segunda creación con la MISMA referencia (carrera simulada): el índice único deshace
        // la transacción completa, incluido el incremento.
        var secondReserved = await counter.TryIncrementAsync(organization);
        Assert.Equal(2, secondReserved);
        await repository.AddAsync(CreateIncident(TenantA, "INC-000001", "Copia de la carrera"));

        await Assert.ThrowsAsync<ReferenceConflictException>(() => unitOfWork.CommitAsync());

        // El incremento se deshizo con la transacción (atomicidad D1) y nada pendiente queda staged.
        Assert.Equal(1, await counter.GetLastNumberAsync(organization));
        Assert.Equal(0, context.ChangeTracker.Entries().Count(entry => entry.State == EntityState.Added));
    }

    // ---------- Guard fail-closed: commit normal con scope abierto ----------

    [Fact]
    public async Task CommitAsync_WithOpenUnconsumedScope_Fails()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);

        await using var scope = await unitOfWork.BeginTransactionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.CommitAsync());

        // Higiene: el test no deja la transacción abierta (consume el scope con rollback).
        await scope.RollbackAsync();
    }

    [Fact]
    public async Task BeginTransactionAsync_Twice_Fails()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);

        await using var first = await unitOfWork.BeginTransactionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.BeginTransactionAsync());

        await first.RollbackAsync();
    }

    /// <summary>El scope es QUIEN abre la transacción: si otra pieza ya abrió la ambiente, el
    /// Begin falla (una sola autoridad transaccional en la ruta explícita, D2).</summary>
    [Fact]
    public async Task BeginTransactionAsync_WithAmbientTransactionOpen_Fails()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfReferenceCounter(context);

        await counter.TryIncrementAsync(TicketingOrganizationId.From(TenantA)); // abre transacción ambiente

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.BeginTransactionAsync());

        // Higiene: revertir la transacción ambiente abierta por el contador.
        var transaction = context.Database.CurrentTransaction;
        Assert.NotNull(transaction);
        await transaction.RollbackAsync();
        await transaction.DisposeAsync();
    }

    // ---------- Scope: ronda completa del round-robin (US-3) ----------

    /// <summary>El contador encuentra la transacción del scope YA abierta (idempotente), escribe
    /// dentro de ella y el commit singular es el del scope: rotación + asignación JUNTAS.</summary>
    [Fact]
    public async Task Scope_Commit_PersistsEverythingWrittenInside()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfAssignmentCounter(context);

        await using (var scope = await unitOfWork.BeginTransactionAsync())
        {
            // Dentro del scope: el upsert del contador (INSERT condicionado D4) participa de la
            // transacción del scope — el SaveChanges interno del contador no la duplica.
            Assert.Equal(0, await counter.NextAsync(TenantA, Guid.NewGuid(), poolCount: 2));
            await scope.CommitAsync();
        }

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(1, await verify.AssignmentCounters.CountAsync());
    }

    /// <summary>D2 (sin magia de dispose): abandonar el scope SIN consumir DESHACE todo lo
    /// escrito dentro — jamás queda un índice consumido sin asignación.</summary>
    [Fact]
    public async Task Scope_DisposeWithoutConsume_RollsBackEverythingWrittenInside()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfAssignmentCounter(context);

        await using (var scope = await unitOfWork.BeginTransactionAsync())
        {
            Assert.Equal(0, await counter.NextAsync(TenantA, Guid.NewGuid(), poolCount: 2));
            // Dispose sin CommitAsync/RollbackAsync: el using abandona la ventana.
        }

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(0, await verify.AssignmentCounters.CountAsync());
    }

    /// <summary>Rollback explícito del scope: mismo resultado que el abandono — estado observable
    /// como ANTES de abrir el scope.</summary>
    [Fact]
    public async Task Scope_Rollback_DiscardsEverythingWrittenInside()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfAssignmentCounter(context);

        await using (var scope = await unitOfWork.BeginTransactionAsync())
        {
            Assert.Equal(0, await counter.NextAsync(TenantA, Guid.NewGuid(), poolCount: 2));
            await scope.RollbackAsync();
        }

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(0, await verify.AssignmentCounters.CountAsync());
    }

    /// <summary>Tras consumir el scope (commit), el flavor normal vuelve a estar disponible:
    /// el guard del commit normal solo protege contra scopes SIN consumir.</summary>
    [Fact]
    public async Task CommitAsync_AfterScopeConsumed_Works()
    {
        await using var fixture = UnitOfWorkSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var unitOfWork = new EfUnitOfWork(context);
        var counter = new EfAssignmentCounter(context);
        var repository = new EfIncidentRepository(context);

        await using (var scope = await unitOfWork.BeginTransactionAsync())
        {
            Assert.Equal(0, await counter.NextAsync(TenantA, Guid.NewGuid(), poolCount: 2));
            await scope.CommitAsync();
        }

        var reserved = await new EfReferenceCounter(context).TryIncrementAsync(TicketingOrganizationId.From(TenantA));
        await repository.AddAsync(CreateIncident(TenantA, Reference.Next(reserved!.Value - 1).Value.Value, "Post-scope"));
        await unitOfWork.CommitAsync();

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(1, await verify.Incidents.CountAsync());
        Assert.Equal(1, await verify.AssignmentCounters.CountAsync());
    }

    // ---------- helpers ----------

    private static Incident CreateIncident(Guid tenant, string reference, string title)
        => Incident.Create(
            TicketingOrganizationId.From(tenant),
            reference,
            title,
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Guid.NewGuid()),
            Clock).Value;

    /// <summary>BD SQLite en memoria con la MIGRACIÓN real aplicada y el interceptor D4 en las
    /// opciones (mismo mecanismo que la composición DI de producción).</summary>
    private sealed class UnitOfWorkSqliteFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private bool _migrated;

        private UnitOfWorkSqliteFixture(SqliteConnection connection) => _connection = connection;

        public static UnitOfWorkSqliteFixture Create()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            return new UnitOfWorkSqliteFixture(connection);
        }

        public FixedfyDbContext CreateContext(ITenantContext tenantContext)
        {
            var options = new DbContextOptionsBuilder<FixedfyDbContext>()
                .UseSqlite(_connection)
                .AddInterceptors(new TenantWriteInterceptor(tenantContext))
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
}
