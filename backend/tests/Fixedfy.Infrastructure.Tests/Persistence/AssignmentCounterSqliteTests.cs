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
/// Tarea 007/T3 offline (SQLite sandbox, migración real): el contador ATÓMICO del round-robin
/// (<c>EfAssignmentCounter</c>, D3/US-2; patrón del <c>EfReferenceCounter</c> de 006). Cubre:
/// la materialización del upsert (<c>CreateInitial</c> → <c>LastNumber</c>=1 → índice 0 YA
/// reservado), la ROTACIÓN 0→1→2→0 con poolCount 3, la validez del MÓDULO aplicado al LEER ante
/// un pool cambiante entre peticiones, el incremento conjunto de <c>Version</c>, la
/// independencia de contadores por <c>(OrganizationId, CategoryId)</c> y el árbol transaccional
/// compartido con el save del caso de uso (commit con
/// <c>EfIncidentRepository.SaveChangesAsync</c>; consumo sin confirmación deshecho al dispose).
/// La concurrencia REAL (candado de fila del UPDATE) se valida dual-BD.
/// </summary>
public sealed class AssignmentCounterSqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CategoryGuid = Guid.Parse("55555555-5555-5555-5555-555555555555");

    // ---------- Upsert: primera materialización ----------

    [Fact]
    public async Task Next_FirstConsumption_MaterializesRowAndReservesIndexZero()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var counter = new EfAssignmentCounter(context);

        // Sin fila previa: upsert materializa (LastNumber=1) y devuelve el índice YA RESERVADO 0.
        Assert.Equal(0, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 3));

        await CommitUseCaseAsync(context);

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var row = await verify.AssignmentCounters.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(TenantA, row.OrganizationId);
        Assert.Equal(CategoryGuid, row.CategoryId);
        Assert.Equal(1, row.LastNumber);
        Assert.Equal(1, row.Version);
    }

    // ---------- Rotación y módulo ----------

    [Fact]
    public async Task Next_RotationWithPoolOfThree_ConsumesZeroOneTwoThenZero()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var counter = new EfAssignmentCounter(context);

        // Rotación completa del pool (3) más una vuelta extra: 0→1→2→0.
        var indices = new List<int>();
        for (var turn = 0; turn < 4; turn++)
        {
            indices.Add(await counter.NextAsync(TenantA, CategoryGuid, poolCount: 3));
        }

        Assert.Equal(new[] { 0, 1, 2, 0 }, indices);

        await CommitUseCaseAsync(context);

        // Cada incremento arrastra la versión (token optimista): 4 consumos → LastNumber 4.
        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var row = await verify.AssignmentCounters.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(4, row.LastNumber);
        Assert.Equal(4, row.Version);
    }

    /// <summary>El MÓDULO se aplica al LEER (contrato del puerto): el índice sigue siendo válido
    /// cuando el pool cambia ENTRE peticiones (agente añadido/retirado del tenant).</summary>
    [Fact]
    public async Task Next_PoolCountChangesBetweenRequests_ModuleStaysValid()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var counter = new EfAssignmentCounter(context);

        // Tres consumos con pool 3 → LastNumber 3.
        Assert.Equal(0, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 3));
        Assert.Equal(1, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 3));
        Assert.Equal(2, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 3));

        // El pool se reduce a 2 (nueva petición): contrato del puerto, el índice es el valor
        // ANTES de incrementar módulo pool → LastNumber 3 mod 2 = 1.
        Assert.Equal(1, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 2));

        // El pool crece a 5 (nueva petición): contrato (LastNumber_resultante − 1) mod pool
        // → (5 - 1) mod 5 = 4.
        Assert.Equal(4, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 5));

        await CommitUseCaseAsync(context);

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var row = await verify.AssignmentCounters.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(5, row.LastNumber);
    }

    [Fact]
    public async Task Next_DifferentCategories_IndependentCounters()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var counter = new EfAssignmentCounter(context);

        var otherCategory = Guid.Parse("66666666-6666-6666-6666-666666666666");

        Assert.Equal(0, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 2));
        Assert.Equal(0, await counter.NextAsync(TenantA, otherCategory, poolCount: 2));

        await CommitUseCaseAsync(context);

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var rows = await verify.AssignmentCounters.IgnoreQueryFilters()
            .OrderBy(row => row.CategoryId)
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(1, row.LastNumber));
    }

    // ---------- Árbol transaccional compartido con el caso de uso ----------

    /// <summary>Límite documentado: el caso de uso consume índice y aborta SIN confirmar el
    /// save — el dispose del contexto deshace la transacción abierta y nunca queda un índice
    /// consumido sin asignación (patrón 006, la rotación no se desincroniza).</summary>
    [Fact]
    public async Task Next_ConsumptionWithoutCommit_IsRolledBackOnContextDispose()
    {
        await using var fixture = LifecycleSqliteFixture.Create();

        await using (var context = fixture.CreateContext(new FakeTenantContext(TenantA)))
        {
            var counter = new EfAssignmentCounter(context);
            Assert.Equal(0, await counter.NextAsync(TenantA, CategoryGuid, poolCount: 2));
            // Sin commit: el contexto se desecha con la transacción abierta → rollback.
        }

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(0, await verify.AssignmentCounters.IgnoreQueryFilters().CountAsync());

        // La rotación sigue limpia: el siguiente consumo vuelve a materializar con índice 0.
        await using var retry = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(0, await new EfAssignmentCounter(retry).NextAsync(TenantA, CategoryGuid, poolCount: 2));
    }

    // ---------- helpers ----------

    /// <summary>Commit del caso de uso (contrato del puerto): el save del repositorio cierra la
    /// transacción ambiental abierta por el contador.</summary>
    private static async Task CommitUseCaseAsync(FixedfyDbContext context) =>
        await new EfIncidentRepository(context).SaveChangesAsync();

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
