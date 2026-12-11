using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// AUD-05/DB-02 (spec 003, triage AUD-01): <c>AuditLogs</c> queda dentro del contrato de
/// aislamiento por tenant. La entidad usa <c>TenantId</c> (nullable: hay eventos de auditoría
/// sin organización resuelta) y NO activa <see cref="TenantModelConvention"/> (que se dispara
/// por la propiedad <c>OrganizationId</c>), así que el filtro se declara explícitamente en
/// <see cref="FixedfyDbContext.OnModelCreating"/>, enraizado en
/// <see cref="FixedfyDbContext.CurrentTenantId"/> —el mismo patrón probado de la convención
/// (EF reevalúa por instancia los member access enraizados en el contexto; un filtro sobre el
/// servicio <c>ITenantContext</c> congelaría el tenant de la primera petición en el modelo
/// cacheado). Puntos de contrato verificados: (1) el filtro EXISTE en el modelo; (2) admite
/// filas del tenant del contexto y RECHAZA las de otros tenants y las huérfanas
/// (<c>TenantId IS NULL</c>); (3) con contexto sin tenant resuelto, cero filas (CR-P1);
/// (4) aislamiento REAL de lectura en SQLite: contexto A no devuelve filas de B.
/// </summary>
public sealed class AuditLogIsolationTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena de diseño puro (solo model building / traducción SQL: nunca se abre).
    private const string DesignOnlyConnectionString = "Host=localhost;Database=fixedfy_audit_tests";

    // ---------- El filtro existe y cumple el contrato de aislamiento ----------

    [Fact]
    public void AuditLogRecord_HasQueryFilter_InModel()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var entityType = context.Model.FindEntityType(typeof(AuditLogRecord));
        Assert.NotNull(entityType);

        // Presencia del filtro en el modelo: cualquier lector futuro de AuditLogs (Reporting,
        // endpoints admin) hereda el aislamiento por defecto, sin configuración adicional.
        var filter = entityType.GetQueryFilter();
        Assert.NotNull(filter);

        var predicate = (Func<AuditLogRecord, bool>)filter.Compile();
        Assert.True(predicate(OwnEntry()), "El filtro no admite un registro de auditoría del tenant del contexto.");
        Assert.False(
            predicate(ForeignEntry()),
            "El filtro admite un registro de auditoría de OTRA organización (fuga A ve B).");
        Assert.False(
            predicate(OrphanEntry()),
            "El filtro admite una fila huérfana (TenantId IS NULL): no pertenece a ninguna organización.");
    }

    [Fact]
    public void AuditLogRecord_NullTenantContext_FilterMatchesNothing()
    {
        using var context = CreateContext(NullTenantContext.Instance);

        var filter = context.Model.FindEntityType(typeof(AuditLogRecord))!.GetQueryFilter();
        Assert.NotNull(filter);

        var predicate = (Func<AuditLogRecord, bool>)filter.Compile();
        Assert.False(predicate(OwnEntry()), "Con contexto sin tenant el filtro coincide con filas propias.");
        Assert.False(predicate(OrphanEntry()), "Sin contexto el filtro devolvería huérfanas (contrato: cero filas).");

        // CR-P1: la guarda IS NOT NULL evita que EF expanda la igualdad a `(col = @p) OR
        // (col IS NULL AND @p IS NULL)`; sin contexto el SQL pliega a un predicado falso.
        var sql = context.Set<AuditLogRecord>().ToQueryString();
        var where = sql[sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase)..];
        Assert.True(
            where.Contains("FALSE", StringComparison.OrdinalIgnoreCase)
            || where.Contains("0 = 1", StringComparison.OrdinalIgnoreCase)
            || where.Contains("= 0", StringComparison.OrdinalIgnoreCase),
            $"El SQL sin contexto debería plegar a falso: {sql}");
    }

    [Fact]
    public void AuditLogRecord_SharedModelCache_FilterReEvaluatedPerContextInstance()
    {
        // Sin PerInstanceModelCacheKeyFactory: el MISMO modelo cacheado por tipo de contexto
        // debe reevaluar el filtro (enraizado en el contexto) por instancia — el tenant de la
        // primera petición no queda congelado (fuga de aislamiento entre solicitudes).
        using var contextA = CreateContext(new FakeTenantContext(TenantA), isolateModel: false);
        var sqlA = contextA.Set<AuditLogRecord>().ToQueryString();
        Assert.Contains(TenantA.ToString(), sqlA, StringComparison.OrdinalIgnoreCase);

        using var contextB = CreateContext(new FakeTenantContext(TenantB), isolateModel: false);
        var sqlB = contextB.Set<AuditLogRecord>().ToQueryString();
        Assert.Contains(TenantB.ToString(), sqlB, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TenantA.ToString(), sqlB, StringComparison.OrdinalIgnoreCase);

        using var contextNull = CreateContext(NullTenantContext.Instance, isolateModel: false);
        var sqlNull = contextNull.Set<AuditLogRecord>().ToQueryString();
        var where = sqlNull[sqlNull.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase)..];
        Assert.True(
            where.Contains("FALSE", StringComparison.OrdinalIgnoreCase)
            || where.Contains("0 = 1", StringComparison.OrdinalIgnoreCase)
            || where.Contains("= 0", StringComparison.OrdinalIgnoreCase),
            $"El SQL sin contexto sobre el modelo compartido debería plegar a falso: {sqlNull}");
    }

    // ---------- Aislamiento real de lectura (SQLite) ----------

    /// <summary>
    /// Escenario pedido por el triage (contexto con tenant A no devuelve filas de audit de B),
    /// con filas huérfanas en la tabla. La escritura (EfAuditLogger, spec 002) no cambia: los
    /// registros siguen llevando el tenant correcto y los INSERT no están sujetos al filtro.
    /// </summary>
    [Fact]
    public async Task AuditLogRecord_TenantA_DoesNotReturnRowsOfTenantB_OrOrphans()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        // Escritura: tres filas (A, B y una huérfana de un evento sin organización resuelta).
        await using (var writer = CreateSqliteContext(connection, NullTenantContext.Instance))
        {
            writer.Database.EnsureCreated();
            writer.AuditLogs.AddRange(OwnEntry(), ForeignEntry(), OrphanEntry());
            await writer.SaveChangesAsync();
        }

        // Lectura con tenant A: SOLO la fila de A (ni B, ni huérfanas).
        await using var readerA = CreateSqliteContext(connection, new FakeTenantContext(TenantA));
        var visible = await readerA.AuditLogs.ToListAsync();

        var entry = Assert.Single(visible);
        Assert.Equal(TenantA, entry.TenantId);

        // Lectura sin contexto resuelto: cero filas (jamás "todas").
        await using var readerNull = CreateSqliteContext(connection, NullTenantContext.Instance);
        Assert.Empty(await readerNull.AuditLogs.ToListAsync());

        // Lectura con tenant B: solo su propia fila.
        await using var readerB = CreateSqliteContext(connection, new FakeTenantContext(TenantB));
        var visibleB = await readerB.AuditLogs.ToListAsync();

        var entryB = Assert.Single(visibleB);
        Assert.Equal(TenantB, entryB.TenantId);
    }

    // ---------- helpers ----------

    private static AuditLogRecord OwnEntry() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantA,
        Action = "User.LoggedIn",
        Entity = "User",
        OccurredAt = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero),
    };

    private static AuditLogRecord ForeignEntry() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantB,
        Action = "User.LoggedIn",
        Entity = "User",
        OccurredAt = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero),
    };

    private static AuditLogRecord OrphanEntry() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = null, // evento sin organización resuelta (p. ej. login previo a derivar tenant)
        Action = "User.LoginFailed",
        Entity = "User",
        OccurredAt = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero),
    };

    private static FixedfyDbContext CreateContext(ITenantContext tenantContext, bool isolateModel = true)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>();

        // Solo model building / compilación de consultas: ninguna cadena apunta a un servidor real.
        options.UseNpgsql(DesignOnlyConnectionString);

        if (isolateModel)
        {
            options.ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKeyFactory>();
        }

        return new FixedfyDbContext(options.Options, tenantContext);
    }

    private static FixedfyDbContext CreateSqliteContext(SqliteConnection connection, ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class PerInstanceModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (context.GetType(), context, designTime);
    }
}
