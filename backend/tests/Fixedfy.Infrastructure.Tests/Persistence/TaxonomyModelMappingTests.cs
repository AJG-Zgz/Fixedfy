using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 005/T3 offline (AGENTS §4, sin conexión): el mapeo de las entidades REALES de la
/// taxonomía (<c>Category</c>/<c>Priority</c>) satisface la convención de tenant y las
/// restricciones del plan §4. Solo model building y compilación de consultas: la cadena de
/// diseño apunta a un puerto muerto y jamás se abre conexión (patrón de
/// <c>TenantFilterConventionTests</c>, que en 001/003 solo pudo probar entidades SINTÉTICAS —
/// aquí se demuestra que las reales también pasan la convención).
/// </summary>
public sealed class TaxonomyModelMappingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena intencionalmente sin credenciales y jamás usada para conectar: solo model building.
    private const string DesignOnlyConnectionString = "Host=localhost;Port=1;Database=fixedfy_taxonomy_conv";

    // ---------- Convención de tenant sobre las entidades REALES ----------

    [Fact]
    public void Category_ConventionTenantFilter_IsAppliedToRealEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var category = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Category));
        Assert.NotNull(category);

        var filter = category.GetQueryFilter();
        Assert.NotNull(filter);

        // Semántica del filtro: coincide solo con el tenant del contexto activo (A no ve B).
        var predicate = (Func<Fixedfy.Domain.Ticketing.Category, bool>)filter.Compile();
        var sample = CreateCategory(TenantA);
        Assert.True(predicate(sample));

        var foreign = CreateCategory(TenantB);
        Assert.False(predicate(foreign));

        // SQL compilado: WHERE por el tenant y el valor del contexto activo en los parámetros.
        var sql = context.Categories.ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OrganizationId", sql, StringComparison.Ordinal);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);

        // Índice de aislamiento de la convención (mono-columna, get-or-create).
        Assert.Contains(
            category.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == "OrganizationId");
    }

    [Fact]
    public void Priority_ConventionTenantFilter_IsAppliedToRealEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var priority = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Priority));
        Assert.NotNull(priority);
        Assert.NotNull(priority.GetQueryFilter());

        var predicate = (Func<Fixedfy.Domain.Ticketing.Priority, bool>)priority.GetQueryFilter()!.Compile();
        var sample = CreatePriority(TenantA);
        Assert.True(predicate(sample));
        Assert.False(predicate(CreatePriority(TenantB)));

        var sql = context.Priorities.ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);

        Assert.Contains(
            priority.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == "OrganizationId");
    }

    // ---------- Facetas del mapeo (plan 005 §4) ----------

    [Fact]
    public void Category_Mapping_TableNameAndUniqueIndex_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var category = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Category))!;

        Assert.Equal("Categories", category.GetTableName());

        var unique = Assert.Single(
            category.GetIndexes(),
            index => index.Properties.Count == 2
                     && index.Properties.Any(property => property.Name == "NameKey"));
        Assert.True(unique.IsUnique);
        Assert.Equal("UX_Categories_OrganizationId_NameKey", unique.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "NameKey" },
            unique.Properties.Select(property => property.Name).ToArray());
    }

    [Fact]
    public void Priority_Mapping_TableNameAndUniqueIndex_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var priority = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Priority))!;

        Assert.Equal("Priorities", priority.GetTableName());

        var unique = Assert.Single(
            priority.GetIndexes(),
            index => index.Properties.Count == 2
                     && index.Properties.Any(property => property.Name == "NameKey"));
        Assert.True(unique.IsUnique);
        Assert.Equal("UX_Priorities_OrganizationId_NameKey", unique.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "NameKey" },
            unique.Properties.Select(property => property.Name).ToArray());
    }

    [Fact]
    public void Category_Columns_NameNameKeyDescription_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var category = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Category))!;

        var name = category.FindProperty("Name")!;
        Assert.False(name.IsNullable);
        Assert.Equal(100, name.GetMaxLength());

        var nameKey = category.FindProperty("NameKey")!;
        Assert.False(nameKey.IsNullable);
        Assert.Equal(100, nameKey.GetMaxLength());

        // Description SOLO en categorías: ≤500, nullable.
        var description = category.FindProperty("Description")!;
        Assert.True(description.IsNullable);
        Assert.Equal(500, description.GetMaxLength());

        // OrganizationId NO nullable (dispara la convención con el contrato de cero filas).
        var organizationId = category.FindProperty("OrganizationId")!;
        Assert.False(organizationId.IsNullable);

        Assert.False(category.FindProperty("IsActive")!.IsNullable);
        Assert.False(category.FindProperty("CreatedAt")!.IsNullable);
        Assert.True(category.FindProperty("UpdatedAt")!.IsNullable);

        // La prioridad NO tiene Description (D2) — verificado en el test de Priority.
        Assert.Null(category.FindProperty("SortOrder"));
    }

    [Fact]
    public void Priority_Columns_SortOrderAndNoDescription_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var priority = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Priority))!;

        // SortOrder SOLO en prioridades: VO convertido a int (tipo proveedor), no nullable.
        var sortOrder = priority.FindProperty("SortOrder")!;
        Assert.False(sortOrder.IsNullable);
        Assert.Equal(typeof(int), sortOrder.GetValueConverter()!.ProviderClrType);

        // Description NO existe en prioridades (D2).
        Assert.Null(priority.FindProperty("Description"));

        Assert.False(priority.FindProperty("OrganizationId")!.IsNullable);
        Assert.Equal(100, priority.FindProperty("Name")!.GetMaxLength());
        Assert.Equal(100, priority.FindProperty("NameKey")!.GetMaxLength());
        Assert.True(priority.FindProperty("UpdatedAt")!.IsNullable);
    }

    // ---------- helpers ----------

    private static FixedfyDbContext CreateContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseNpgsql(DesignOnlyConnectionString)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private static Fixedfy.Domain.Ticketing.Category CreateCategory(Guid organizationId)
        => Fixedfy.Domain.Ticketing.Category.Create(
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(organizationId),
            "Software",
            null,
            new FixedClock()).Value;

    private static Fixedfy.Domain.Ticketing.Priority CreatePriority(Guid organizationId)
        => Fixedfy.Domain.Ticketing.Priority.Create(
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(organizationId),
            "Media",
            2,
            new FixedClock()).Value;

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class FixedClock : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    }
}
