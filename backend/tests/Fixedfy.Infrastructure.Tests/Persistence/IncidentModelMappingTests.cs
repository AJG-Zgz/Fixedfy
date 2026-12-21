using Fixedfy.Application.Ports;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 006/T3 offline (AGENTS §4, sin conexión): el mapeo de las entidades REALES de las
/// incidencias (<c>Incident</c>, spec 006 plan §4) y del contador de referencias
/// (<c>ReferenceCounterRecord</c>, registro de Infrastructure) satisface la convención de tenant
/// y las restricciones del plan. Solo model building y compilación de consultas: la cadena de
/// diseño apunta a un puerto muerto y jamás se abre conexión (patrón de
/// <c>TaxonomyModelMappingTests</c>, spec 005).
/// </summary>
public sealed class IncidentModelMappingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena intencionalmente sin credenciales y jamás usada para conectar: solo model building.
    private const string DesignOnlyConnectionString = "Host=localhost;Port=1;Database=fixedfy_incidents_conv";

    // ---------- Convención de tenant sobre las entidades REALES ----------

    [Fact]
    public void Incident_ConventionTenantFilter_IsAppliedToRealEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var incidentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Incident))!;
        Assert.NotNull(incidentType.GetQueryFilter());

        var predicate = (Func<Fixedfy.Domain.Ticketing.Incident, bool>)incidentType.GetQueryFilter()!.Compile();
        var own = CreateIncident(TenantA, "INC-000001");
        Assert.True(predicate(own));

        var foreign = CreateIncident(TenantB, "INC-000001");
        Assert.False(predicate(foreign));

        // SQL compilado: WHERE por el tenant y el valor del contexto activo en los parámetros.
        var sql = context.Incidents.ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OrganizationId", sql, StringComparison.Ordinal);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);

        // Índice de aislamiento de la convención (mono-columna, get-or-create).
        Assert.Contains(
            incidentType.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == "OrganizationId");
    }

    [Fact]
    public void ReferenceCounter_ConventionTenantFilter_IsAppliedToRealEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var counterType = context.Model.FindEntityType(typeof(ReferenceCounterRecord))!;
        Assert.NotNull(counterType.GetQueryFilter());

        var predicate = (Func<ReferenceCounterRecord, bool>)counterType.GetQueryFilter()!.Compile();
        Assert.True(predicate(ReferenceCounterRecord.CreateInitial(TenantA)));
        Assert.False(predicate(ReferenceCounterRecord.CreateInitial(TenantB)));

        var sql = context.ReferenceCounters.ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OrganizationId", sql, StringComparison.Ordinal);

        Assert.Contains(
            counterType.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == "OrganizationId");
    }

    // ---------- Facetas del mapeo (plan 006 §4) ----------

    [Fact]
    public void Incident_Mapping_TableNameAndIndexes_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var incidentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Incident))!;

        Assert.Equal("Incidents", incidentType.GetTableName());

        // Árbitro FINAL de la unicidad de la referencia por tenant (D1, regla 2).
        var unique = Assert.Single(
            incidentType.GetIndexes(),
            index => index.Properties.Count == 2
                     && index.Properties.Any(property => property.Name == "Reference"));
        Assert.True(unique.IsUnique);
        Assert.Equal("UX_Incidents_OrganizationId_Reference", unique.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "Reference" },
            unique.Properties.Select(property => property.Name).ToArray());

        // Índice de consulta de la lista (US-2): filtro por tenant + ventana temporal.
        var query = Assert.Single(
            incidentType.GetIndexes(),
            index => index.Properties.Count == 2
                     && index.Properties.Any(property => property.Name == "CreatedAt"));
        Assert.False(query.IsUnique);
        Assert.Equal("IX_Incidents_OrganizationId_CreatedAt", query.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "CreatedAt" },
            query.Properties.Select(property => property.Name).ToArray());
    }

    [Fact]
    public void Incident_Columns_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var incidentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Incident))!;

        // Reference ≤16 requerido (margen sobre Reference.MaxLength=14 del VO; plan §4 «nvarchar ≤16»).
        var reference = incidentType.FindProperty("Reference")!;
        Assert.False(reference.IsNullable);
        Assert.Equal(16, reference.GetMaxLength());
        Assert.Equal(typeof(string), reference.GetValueConverter()!.ProviderClrType);

        // Title ≤150 requerido; Status ≤20 requerido.
        Assert.Equal(150, incidentType.FindProperty("Title")!.GetMaxLength());
        Assert.False(incidentType.FindProperty("Title")!.IsNullable);
        Assert.Equal(20, incidentType.FindProperty("Status")!.GetMaxLength());
        Assert.False(incidentType.FindProperty("Status")!.IsNullable);

        // DescriptionMarkdown SIN longitud de columna (nvarchar(max)/text): el límite ≤10.000
        // es un invariante del VO (D2).
        var description = incidentType.FindProperty("DescriptionMarkdown")!;
        Assert.False(description.IsNullable);
        Assert.Null(description.GetMaxLength());

        // Claves de taxonomía y actor: Guid no nullable SIN FK (integridad lógica, plan §4).
        Assert.False(incidentType.FindProperty("CategoryId")!.IsNullable);
        Assert.False(incidentType.FindProperty("PriorityId")!.IsNullable);
        Assert.False(incidentType.FindProperty("CreatedBy")!.IsNullable);
        Assert.Null(incidentType.FindOwnership());
        Assert.Empty(incidentType.GetForeignKeys());

        // Sellos temporales: CreatedAt requerido, UpdatedAt nullable (006 no muta el estado).
        Assert.False(incidentType.FindProperty("CreatedAt")!.IsNullable);
        Assert.True(incidentType.FindProperty("UpdatedAt")!.IsNullable);

        // La PK es el Id (VO convertido a Guid, nunca generado por la BD).
        var id = incidentType.FindProperty("Id")!;
        Assert.Equal(typeof(Guid), id.GetValueConverter()!.ProviderClrType);
        Assert.Equal(new[] { "Id" }, incidentType.FindPrimaryKey()!.Properties.Select(p => p.Name).ToArray());

        // La descripción es obligatoria (nvarchar(max)) y el status llega como string del VO.
        Assert.Equal(typeof(string), incidentType.FindProperty("Status")!.GetValueConverter()!.ProviderClrType);
    }

    [Fact]
    public void ReferenceCounter_Mapping_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var counterType = context.Model.FindEntityType(typeof(ReferenceCounterRecord))!;

        Assert.Equal("ReferenceCounters", counterType.GetTableName());

        // La clave ES el tenant: una fila por organización (patrón del plan §4).
        var organizationId = counterType.FindProperty("OrganizationId")!;
        Assert.False(organizationId.IsNullable);
        Assert.Equal(new[] { "OrganizationId" }, counterType.FindPrimaryKey()!.Properties.Select(p => p.Name).ToArray());

        // LastNumber requerido; Version = token de concurrencia (patrón RefreshToken.Version de 003).
        Assert.False(counterType.FindProperty("LastNumber")!.IsNullable);
        Assert.True(counterType.FindProperty("Version")!.IsConcurrencyToken);
    }

    // ---------- Facetas del mapeo 007 (T3: ciclo de vida) ----------

    /// <summary>Las dos columnas nullable del ciclo de vida (spec 007, plan §4) existen en el
    /// mapping y salen en el script de creación SIN SQL específico de motor (el DDL lo deriva
    /// cada proveedor del mapping: uuid/timestamptz en Postgres, TEXT en SQLite).</summary>
    [Fact]
    public void Incident_LifecycleColumns_AreNullableAndPresentInCreateScript()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var incidentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Incident))!;

        // NULL = «sin asignar» (sin backfill: las incidencias de 006 quedan así).
        var assignedTo = incidentType.FindProperty("AssignedTo")!;
        Assert.True(assignedTo.IsNullable);
        Assert.Equal(typeof(Guid), assignedTo.GetValueConverter()!.ProviderClrType);

        var assignedAt = incidentType.FindProperty("AssignedAt")!;
        Assert.True(assignedAt.IsNullable);

        // Tipo de store derivado del mapping (convención Npgsql en el modelo de diseño): el DDL
        // lo traduce cada proveedor (uuid/timestamptz en Postgres, TEXT en SQLite) — se asserta
        // el TIPO del modelo y la presencia de la columna, no el string exacto del script.
        Assert.Equal("uuid", assignedTo.GetColumnType());
        Assert.Equal("timestamp with time zone", assignedAt.GetColumnType());

        var script = context.Database.GenerateCreateScript();
        Assert.Contains("\"AssignedTo\"", script, StringComparison.Ordinal);
        Assert.Contains("\"AssignedAt\"", script, StringComparison.Ordinal);
    }

    /// <summary>La conversación es una entidad HIJA mapeada STANDALONE (spec 007, plan §4):
    /// sin relación EF ⇒ ninguna FK (jamás «REFERENCES "Incidents"»), sombras de enlace Guid no
    /// nullable estampadas por el repositorio, filtro global de tenant sobre la sombra e índice
    /// compuesto de lectura con la columna de tenant primero.</summary>
    [Fact]
    public void IncidentComment_StandaloneMapping_NoForeignKey_WithCompositeReadIndex()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var commentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.IncidentComment))!;

        Assert.Equal("IncidentComments", commentType.GetTableName());

        // Integridad LÓGICA (plan §4, patrón 006): ninguna FK en el modelo.
        Assert.Empty(commentType.GetForeignKeys());

        var script = context.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE \"IncidentComments\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("REFERENCES \"Incidents\"", script, StringComparison.Ordinal);

        // Sombras de enlace: Guid no nullable, jamás generadas por BD.
        var incidentShadow = commentType.FindProperty("IncidentId")!;
        var organizationShadow = commentType.FindProperty("OrganizationId")!;
        Assert.False(incidentShadow.IsNullable);
        Assert.False(organizationShadow.IsNullable);

        // El filtro de tenant vive sobre la sombra (declarado en FixedfyDbContext, no en la convención).
        Assert.NotNull(commentType.GetQueryFilter());

        // Índice compuesto de lectura de la conversación (US-4), tenant primero.
        var readIndex = Assert.Single(
            commentType.GetIndexes(),
            index => index.Properties.Count == 3);
        Assert.False(readIndex.IsUnique);
        Assert.Equal("IX_IncidentComments_OrganizationId_IncidentId_CreatedAt", readIndex.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "IncidentId", "CreatedAt" },
            readIndex.Properties.Select(property => property.Name).ToArray());
    }

    /// <summary>El contador del round-robin es una fila por (tenant, categoría): la PK ES la
    /// pareja, <c>Version</c> lleva la concurrencia optimista (patrón <c>ReferenceCounter</c> de
    /// 006) y la convención aporta filtro + índice de aislamiento por declarar
    /// <c>OrganizationId</c> (primera columna de la PK).</summary>
    [Fact]
    public void AssignmentCounter_Mapping_CompositePrimaryKeyAndVersionConcurrencyToken()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var counterType = context.Model.FindEntityType(typeof(AssignmentCounterRecord))!;

        Assert.Equal("AssignmentCounters", counterType.GetTableName());
        Assert.Equal(
            new[] { "OrganizationId", "CategoryId" },
            counterType.FindPrimaryKey()!.Properties.Select(property => property.Name).ToArray());

        var organizationId = counterType.FindProperty("OrganizationId")!;
        Assert.False(organizationId.IsNullable);

        // Revisión optimista para mutaciones por change tracker (el UPDATE atómico del
        // round-robin incrementa versión y número en la misma pasada).
        Assert.True(counterType.FindProperty("Version")!.IsConcurrencyToken);

        Assert.NotNull(counterType.GetQueryFilter());
    }

    // ---------- helpers ----------

    private static FixedfyDbContext CreateContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseNpgsql(DesignOnlyConnectionString)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private static Fixedfy.Domain.Ticketing.Incident CreateIncident(Guid organizationId, string reference)
        => Fixedfy.Domain.Ticketing.Incident.Create(
            OrganizationId.From(organizationId),
            reference,
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Guid.NewGuid()),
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
