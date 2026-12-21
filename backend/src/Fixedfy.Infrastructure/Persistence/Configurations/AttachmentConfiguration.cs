using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Attachment"/> (spec 008 §3, plan §4; tarea T3). Entidad HIJA
/// de la raíz <see cref="Incident"/>: la colección privada <c>_attachments</c> de la raíz es la
/// ÚNICA vía de crecimiento (AGENTS §2) y la persistencia/lectura SIEMPRE ocurre a través de ella
/// (el repositorio hidrata el campo al cargar y da de alta las nuevas al guardar). El mapeo es
/// deliberadamente SIN RELACIÓN de navegación EF (ver remarks): la integridad de
/// <c>IncidentId</c> es LÓGICA (plan §4 «sin FK — integridad lógica, patrón 006/007»).
/// </summary>
/// <remarks>
/// <para>
/// <b>Propiedades SHADOW (contrato con Domain 008, patrón de <see cref="IncidentCommentConfiguration"/>)</b>:
/// la entidad hija NO declara <c>OrganizationId</c> ni <c>IncidentId</c> (la pertenencia al
/// agregado es implícita — solo existe vía raíz). Infrastructure las introduce como propiedades
/// shadow (<c>Guid</c> no nullable) que el repositorio rellena SIEMPRE desde la raíz:
/// <c>IncidentId</c> y <c>OrganizationId</c> al dar de alta un adjunto nuevo
/// (<c>EfIncidentRepository.SaveChangesAsync</c>) y al materializar (columnas físicas
/// persistidas). Con la shadow <c>OrganizationId</c>, el filtro de tenant declarado en
/// <see cref="FixedfyDbContext.OnModelCreating"/> (ANTES de la convención, que no puede
/// construir su filtro por reflexión de propiedad CLR sobre shadow) acota TODA lectura;
/// <see cref="TenantModelConvention"/> aporta el índice mono-columna de aislamiento
/// (get-or-create, same contract que el resto del modelo).
/// </para>
/// <para>
/// <b>Sin FK</b> (plan §4, patrón 006/007): la validez del enlace adjunto→incidencia es lógica
/// (el repositorio solo escribe adjuntos de la raíz cargada del tenant, con el id leído en la
/// MISMA petición); sin navegación EF no hay columna FK generada por migración ni cascadas sobre
/// datos que jamás se borran físicamente. Dos índices: el compuesto
/// <c>(OrganizationId, IncidentId, CreatedAt)</c> cubre el listado del detalle (US-3, tenant
/// primero) y el único-tenant <c>(OrganizationId, StorageKey)</c> es el árbitro del lookup de
/// descarga (D5/US-2) — el mismo arbitraje que <c>UX_Incidents_OrganizationId_Reference</c>:
/// la UNICIDAD es POR TENANT (la clave es opaca del proveedor y siempre se resuelve dentro de
/// la organización del contexto; la unicidad GLOBAL no se aplica — con el filtro de tenant el
/// lookup jamás cruza organizaciones y el patrón del repo arbitra unicidad por tenant). La
/// violación del índice es práctica-imposible (claves Guid del proveedor) y NO se traduce a un
/// error de dominio: ante una colisión real la <see cref="DbUpdateException"/> sube intacta
/// (dato corrupto, sin oráculo).
/// </para>
/// <para>
/// <b>Límites de columna</b>: <c>FileName</c> ≤255 (límite del VO <see cref="AttachmentFileName"/>
/// replicado en columna, como Reference/Title en <see cref="IncidentConfiguration"/>);
/// <c>StorageKey</c> ≤128 (<see cref="StorageKey.MaxLength"/>); <c>ContentType</c> ≤127 con
/// margen sobre el valor más largo de la allowlist D3 (70 caracteres, docx/xlsx);
/// <c>SizeBytes</c> es un entero requerido SIN check constraint (patrón del repo: ninguna tabla
/// lo usa — el invariante &gt;0 y ≤10 MB vive en Domain <see cref="Attachment"/>/
/// <see cref="Incident.AddAttachment"/> como barrera de forma y en Application como validación
/// del stream real, D3). Sin SQL de motor y sin value converters «extra»: los VOs usan
/// <c>HasConversion</c> al tipo proveedor (patrón 005/006/007).
/// </para>
/// </remarks>
public sealed class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    /// <summary>Nombres de las propiedades shadow de enlace (contrato interno de T3).</summary>
    internal const string IncidentIdShadowName = "IncidentId";
    internal const string OrganizationIdShadowName = TenantModelConvention.OrganizationIdPropertyName;

    /// <summary>
    /// Longitud de columna del content-type: 127 con margen sobre el valor más largo de la
    /// allowlist D3 (docx = 70 caracteres; <see cref="StoredContentType.AllowedValues"/>); el VO
    /// sigue siendo la autoridad de forma.
    /// </summary>
    public const int ContentTypeMaxLength = 127;

    public void Configure(EntityTypeBuilder<Attachment> builder)
    {
        builder.ToTable("Attachments");
        builder.HasKey(attachment => attachment.Id);

        builder.Property(attachment => attachment.Id)
            .HasConversion(id => id.Value, value => AttachmentId.From(value))
            .ValueGeneratedNever();

        // Sombras de enlace (ver remarks): no existen en Domain; el repositorio las estampa.
        builder.Property<Guid>(IncidentIdShadowName).IsRequired();
        builder.Property<Guid>(OrganizationIdShadowName).IsRequired();

        builder.Property(attachment => attachment.StorageKey)
            .HasConversion(key => key.Value, value => StorageKey.Create(value).Value)
            .HasMaxLength(StorageKey.MaxLength)
            .IsRequired();

        builder.Property(attachment => attachment.FileName)
            .HasConversion(fileName => fileName.Value, value => AttachmentFileName.Create(value).Value)
            .HasMaxLength(AttachmentFileName.MaxLength)
            .IsRequired();

        builder.Property(attachment => attachment.ContentType)
            .HasConversion(contentType => contentType.Value, value => StoredContentType.Create(value).Value)
            .HasMaxLength(ContentTypeMaxLength)
            .IsRequired();

        // El invariante >0 (y ≤10 MB, D3) vive en Domain: barrera de forma del agregado; sin
        // check constraint (patrón del repo, ver remarks).
        builder.Property(attachment => attachment.SizeBytes).IsRequired();

        builder.Property(attachment => attachment.UploadedBy)
            .HasConversion(actor => actor.Value, value => ActorId.From(value))
            .IsRequired();

        builder.Property(attachment => attachment.CreatedAt).IsRequired();

        // Lookup de descarga (D5/US-2): por clave opaca DENTRO del tenant — único-tenant, el
        // mismo arbitraje por tenant que la referencia de la incidencia (ver remarks).
        builder.HasIndex(OrganizationIdShadowName, nameof(Attachment.StorageKey))
            .IsUnique()
            .HasDatabaseName("UX_Attachments_OrganizationId_StorageKey");

        // Listado del detalle (US-3): por incidente del tenant, orden temporal DESC, tenant
        // primero (aislamiento).
        builder.HasIndex(OrganizationIdShadowName, IncidentIdShadowName, nameof(Attachment.CreatedAt))
            .HasDatabaseName("IX_Attachments_OrganizationId_IncidentId_CreatedAt");
    }
}
