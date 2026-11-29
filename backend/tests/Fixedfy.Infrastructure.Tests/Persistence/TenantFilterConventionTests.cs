using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 3.3 (deltas <c>multi-tenant-foundation</c> "Filtrado automático por organización" y
/// <c>data-platform</c> "Selección de proveedor por configuración"). La convención de filtro
/// global + índice por <c>OrganizationId</c> se verifica con entidades SINTÉTICAS (decisión P1 de
/// specs/001: sin tablas ni migraciones de negocio en esta fase) y sin conexión a ninguna base de
/// datos: solo construcción de modelo y compilación de consultas a SQL (nunca se abre conexión).
/// </summary>
/// <remarks>
/// El filtro se construye enraizado en la propiedad <c>CurrentTenantId</c> del propio
/// <see cref="FixedfyDbContext"/> —patrón documentado por EF—, de modo que el modelo cacheado por
/// tipo se reevalúa POR INSTANCIA de contexto (el test
/// <see cref="TenantFilter_SharedModelCache_FilterReEvaluatedPerContextInstance"/> lo demuestra y
/// cierra la fuga de congelar el tenant de la primera petición).
/// </remarks>
public sealed class TenantFilterConventionTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena intencionalmente sin credenciales y jamás usada para conectar: solo model building.
    private const string DesignOnlyConnectionString = "Host=localhost;Database=fixedfy_conv_tests";

    [Fact]
    public void TenantFilter_Convention_EntityWithOrganizationId_IsFiltered()
    {
        using var context = CreateIsolatedProbeContext(new FakeTenantContext(TenantA));

        var incident = context.Model.FindEntityType(typeof(SyntheticIncident));
        Assert.NotNull(incident);

        var filter = incident.GetQueryFilter();
        Assert.NotNull(filter);

        // Semántica del filtro: coincide solo con el tenant del contexto activo (A no ve B).
        var predicate = (Func<SyntheticIncident, bool>)filter.Compile();
        Assert.True(predicate(new SyntheticIncident { OrganizationId = TenantA }));
        Assert.False(predicate(new SyntheticIncident { OrganizationId = TenantB }));

        // SQL compilado: WHERE por el tenant y el valor del contexto activo en los parámetros.
        var sql = context.Set<SyntheticIncident>().ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(SyntheticIncident.OrganizationId), sql, StringComparison.Ordinal);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);

        // Escape de la frontera: IgnoreQueryFilters deja de filtrar ⇒ PROHIBIDO en código de
        // feature (AGENTS.md §15; la auditoría con datos reales es la spec 003).
        var unfiltered = context.Set<SyntheticIncident>().IgnoreQueryFilters().ToQueryString();
        Assert.DoesNotContain("WHERE", unfiltered, StringComparison.OrdinalIgnoreCase);

        // Índice por convención sobre la columna de aislamiento.
        Assert.Contains(
            incident.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == nameof(SyntheticIncident.OrganizationId));
    }

    [Fact]
    public void TenantFilter_Convention_EntityWithoutOrganizationId_IsUntouched()
    {
        using var context = CreateIsolatedProbeContext(new FakeTenantContext(TenantA));

        var shared = context.Model.FindEntityType(typeof(SharedNote));
        Assert.NotNull(shared);

        // Entidades de tenancy/compartidas sin OrganizationId: sin filtro, sin índice.
        Assert.Null(shared.GetQueryFilter());
        Assert.Empty(shared.GetIndexes());

        var sql = context.Set<SharedNote>().ToQueryString();
        Assert.DoesNotContain("WHERE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TenantFilter_NullTenantContext_MatchesNothing()
    {
        Assert.Null(NullTenantContext.Instance.TenantId);

        using var context = CreateIsolatedProbeContext(NullTenantContext.Instance);

        var incident = context.Model.FindEntityType(typeof(SyntheticIncident));
        Assert.NotNull(incident);
        var filter = incident.GetQueryFilter();
        Assert.NotNull(filter);

        // Sin contexto resuelto el filtro no coincide con NADA (nunca "todas las filas").
        var predicate = (Func<SyntheticIncident, bool>)filter.Compile();
        Assert.False(predicate(new SyntheticIncident { OrganizationId = TenantA }));
        Assert.False(predicate(new SyntheticIncident { OrganizationId = Guid.Empty }));

        // Y el SQL lo refleja: EF 8+Npgsql pliega la comparación nullificada a `WHERE FALSE` —
        // sin contexto resuelto es imposible que ninguna fila coincida (nunca "todas").
        var sql = context.Set<SyntheticIncident>().ToQueryString();
        Assert.Contains("WHERE FALSE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TenantFilter_SharedModelCache_FilterReEvaluatedPerContextInstance()
    {
        // Sin aislamiento de modelo (cache por tipo, como en producción): el modelo se construye
        // con el contexto A y AUN ASÍ el SQL del contexto B parametriza B. Es la garantía de que
        // el patrón enraizado en el contexto no congela el tenant entre peticiones.
        using var contextA = CreateProbeContext(new FakeTenantContext(TenantA), useSqlServer: false);
        Assert.Contains(TenantA.ToString(), contextA.Set<SyntheticIncident>().ToQueryString(), StringComparison.OrdinalIgnoreCase);

        using var contextB = CreateProbeContext(new FakeTenantContext(TenantB), useSqlServer: false);
        var sqlB = contextB.Set<SyntheticIncident>().ToQueryString();
        Assert.Contains(TenantB.ToString(), sqlB, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TenantA.ToString(), sqlB, StringComparison.OrdinalIgnoreCase);

        using var contextNull = CreateProbeContext(NullTenantContext.Instance, useSqlServer: false);
        var sqlNull = contextNull.Set<SyntheticIncident>().ToQueryString();

        // Con modelo compartido, el contexto sin tenant produce `WHERE FALSE` (plegado por EF):
        // la reevaluación por instancia no solo cambia el parámetro, cambia el plan.
        Assert.Contains("WHERE FALSE", sqlNull, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EfProvider_SwitchPostgresSqlServer_SameModelApplies()
    {
        using var postgres = CreateIsolatedProbeContext(new FakeTenantContext(TenantA), useSqlServer: false);
        using var sqlServer = CreateIsolatedProbeContext(new FakeTenantContext(TenantA), useSqlServer: true);

        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", postgres.Database.ProviderName);
        Assert.Equal("Microsoft.EntityFrameworkCore.SqlServer", sqlServer.Database.ProviderName);

        // Mismo modelo en ambos motores: mismas entidades, mismo filtro (expresión idéntica,
        // enraizada en el contexto) y mismos índices. Sin SQL crudo específico de motor.
        var postgresDescription = DescribeModel(postgres);
        var sqlServerDescription = DescribeModel(sqlServer);

        Assert.Equal(postgresDescription, sqlServerDescription);
        Assert.Contains(nameof(SyntheticIncident), postgresDescription, StringComparison.Ordinal);
        Assert.Contains(nameof(FixedfyDbContext.CurrentTenantId), postgresDescription, StringComparison.Ordinal);
    }

    private static string DescribeModel(DbContext context) => string.Join(
        ";",
        context.Model
            .GetEntityTypes()
            .OrderBy(entityType => entityType.Name, StringComparer.Ordinal)
            .Select(entityType => string.Join(
                " | ",
                entityType.Name,
                entityType.GetQueryFilter()?.ToString() ?? "<sin-filtro>",
                string.Join(
                    "+",
                    entityType.GetIndexes()
                        .SelectMany(index => index.Properties)
                        .Select(property => property.Name)
                        .OrderBy(name => name, StringComparer.Ordinal)))));

    /// <summary>
    /// Probe con modelo aislado por instancia (<c>IModelCacheKeyFactory</c> de test) para que los
    /// asserts que inspeccionan la expresión cruda del filtro no dependan del orden/paralelismo
    /// de xUnit. NO es el modo de producción: ese es el que cubre
    /// <see cref="TenantFilter_SharedModelCache_FilterReEvaluatedPerContextInstance"/>.
    /// </summary>
    private static ConventionProbeContext CreateIsolatedProbeContext(
        ITenantContext tenantContext,
        bool useSqlServer = false)
        => CreateProbeContext(tenantContext, useSqlServer, isolateModel: true);

    private static ConventionProbeContext CreateProbeContext(
        ITenantContext tenantContext,
        bool useSqlServer,
        bool isolateModel = false)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>();

        // Solo model building/query compilation: ninguna cadena apunta a un servidor real y jamás
        // se abre conexión.
        if (useSqlServer)
        {
            options.UseSqlServer(DesignOnlyConnectionString);
        }
        else
        {
            options.UseNpgsql(DesignOnlyConnectionString);
        }

        if (isolateModel)
        {
            options.ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKeyFactory>();
        }

        return new ConventionProbeContext(options.Options, tenantContext);
    }

    /// <summary>
    /// Contexto de prueba que registra entidades sintéticas ANTES de que la convención de
    /// <see cref="FixedfyDbContext"/> recorra el modelo. P1: las entidades de negocio reales no
    /// existen en esta fase, así que solo aquí (proyecto de test) se materializan.
    /// </summary>
    private sealed class ConventionProbeContext(DbContextOptions<FixedfyDbContext> options, ITenantContext tenantContext)
        : FixedfyDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SyntheticIncident>();
            modelBuilder.Entity<SharedNote>();
            base.OnModelCreating(modelBuilder);
        }
    }

    private sealed class PerInstanceModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (context.GetType(), context, designTime);
    }

    private sealed record SyntheticIncident
    {
        public Guid Id { get; init; }

        public Guid OrganizationId { get; init; }
    }

    private sealed record SharedNote
    {
        public Guid Id { get; init; }
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
