using Fixedfy.Application.Ports;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 008/T3 offline (AGENTS §4, sin conexión): el mapeo de la entidad REAL
/// <c>Attachment</c> (hija de la raíz <c>Incident</c>, spec 008 §3/plan §4) satisface la
/// convención de tenant y las restricciones del plan. Solo model building y compilación de
/// consultas: la cadena de diseño apunta a un puerto muerto y jamás se abre conexión (patrón de
/// <c>IncidentModelMappingTests</c>, spec 006/007).
/// </summary>
public sealed class AttachmentModelMappingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena intencionalmente sin credenciales y jamás usada para conectar: solo model building.
    private const string DesignOnlyConnectionString = "Host=localhost;Port=1;Database=fixedfy_attachments_conv";

    [Fact]
    public void Attachment_ConventionTenantFilter_IsAppliedToRealEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var attachmentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Attachment))!;
        Assert.NotNull(attachmentType.GetQueryFilter());

        var sql = context.Attachments.ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OrganizationId", sql, StringComparison.Ordinal);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);

        // Índice de aislamiento de la convención (mono-columna, get-or-create).
        Assert.Contains(
            attachmentType.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == "OrganizationId");
    }

    [Fact]
    public void Attachment_Mapping_TableNameAndIndexes_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var attachmentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Attachment))!;

        Assert.Equal("Attachments", attachmentType.GetTableName());

        // Lookup de descarga (D5/US-2): único POR TENANT (el mismo arbitraje por tenant que la
        // referencia de la incidencia; la unicidad GLOBAL no se aplica).
        var lookup = Assert.Single(
            attachmentType.GetIndexes(),
            index => index.Properties.Count == 2
                     && index.Properties.Any(property => property.Name == "StorageKey"));
        Assert.True(lookup.IsUnique);
        Assert.Equal("UX_Attachments_OrganizationId_StorageKey", lookup.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "StorageKey" },
            lookup.Properties.Select(property => property.Name).ToArray());

        // Listado del detalle (US-3): tenant primero, por incidente, orden temporal.
        var listing = Assert.Single(
            attachmentType.GetIndexes(),
            index => index.Properties.Count == 3);
        Assert.False(listing.IsUnique);
        Assert.Equal("IX_Attachments_OrganizationId_IncidentId_CreatedAt", listing.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "IncidentId", "CreatedAt" },
            listing.Properties.Select(property => property.Name).ToArray());
    }

    /// <summary>Los adjuntos son una entidad HIJA mapeada STANDALONE (spec 008, plan §4):
    /// sin relación EF ⇒ ninguna FK (jamás «REFERENCES "Incidents"»), sombras de enlace Guid no
    /// nullable estampadas por el repositorio, filtro global de tenant sobre la sombra.</summary>
    [Fact]
    public void Attachment_StandaloneMapping_NoForeignKey_WithLinkShadows()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var attachmentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Attachment))!;

        // Integridad LÓGICA (plan §4, patrón 006/007): ninguna FK en el modelo; tampoco owned.
        Assert.Empty(attachmentType.GetForeignKeys());
        Assert.Null(attachmentType.FindOwnership());

        var script = context.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE \"Attachments\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("REFERENCES \"Incidents\"", script, StringComparison.Ordinal);

        // Sombras de enlace: Guid no nullable, jamás generadas por BD.
        var incidentShadow = attachmentType.FindProperty("IncidentId")!;
        var organizationShadow = attachmentType.FindProperty("OrganizationId")!;
        Assert.False(incidentShadow.IsNullable);
        Assert.False(organizationShadow.IsNullable);

        // El filtro de tenant vive sobre la sombra (declarado en FixedfyDbContext, no en la convención).
        Assert.NotNull(attachmentType.GetQueryFilter());

        // La PK es el Id (VO convertido a Guid, nunca generado por la BD).
        Assert.Equal(typeof(Guid), attachmentType.FindProperty("Id")!.GetValueConverter()!.ProviderClrType);
        Assert.Equal(new[] { "Id" }, attachmentType.FindPrimaryKey()!.Properties.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Attachment_Columns_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var attachmentType = context.Model.FindEntityType(typeof(Fixedfy.Domain.Ticketing.Attachment))!;

        // StorageKey ≤128 requerido (límite del VO replicado en columna).
        var storageKey = attachmentType.FindProperty("StorageKey")!;
        Assert.False(storageKey.IsNullable);
        Assert.Equal(StorageKey.MaxLength, storageKey.GetMaxLength());
        Assert.Equal(typeof(string), storageKey.GetValueConverter()!.ProviderClrType);

        // FileName ≤255 requerido; ContentType ≤127 requerido (margen sobre la allowlist D3).
        var fileName = attachmentType.FindProperty("FileName")!;
        Assert.False(fileName.IsNullable);
        Assert.Equal(255, fileName.GetMaxLength());

        var contentType = attachmentType.FindProperty("ContentType")!;
        Assert.False(contentType.IsNullable);
        Assert.Equal(127, contentType.GetMaxLength());
        Assert.Equal(typeof(string), contentType.GetValueConverter()!.ProviderClrType);

        // SizeBytes: entero requerido SIN check constraint (el invariante >0 y ≤10 MB vive en
        // Domain — barrera de forma del agregado — y en Application, D3).
        Assert.False(attachmentType.FindProperty("SizeBytes")!.IsNullable);
        Assert.Null(attachmentType.FindProperty("SizeBytes")!.GetMaxLength());

        // UploadedBy: Guid opaco requerido SIN FK a Users (email por join en lectura, D8).
        Assert.False(attachmentType.FindProperty("UploadedBy")!.IsNullable);

        // Sellos temporales: CreatedAt requerido.
        Assert.False(attachmentType.FindProperty("CreatedAt")!.IsNullable);
    }

    // ---------- helpers ----------

    private static FixedfyDbContext CreateContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseNpgsql(DesignOnlyConnectionString)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
