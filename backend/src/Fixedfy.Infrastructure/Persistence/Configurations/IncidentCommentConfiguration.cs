using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="IncidentComment"/> (spec 007 §3, plan §4; tarea T3).
/// Entidad HIJA de la raíz <see cref="Incident"/>: la colección privada <c>_comments</c> de la
/// raíz es la ÚNICA vía de crecimiento (AGENTS §2) y la persistencia/lectura SIEMPRE ocurre a
/// través de ella (el repositorio hidrata el campo al cargar y da de alta las nuevas al
/// guardar). El mapeo es deliberadamente SIN RELACIÓN de navegación EF (ver remarks): la
/// integridad de <c>IncidentId</c> es LÓGICA (plan §4 «sin FK — integridad lógica, patrón 006»).
/// </summary>
/// <remarks>
/// <para>
/// <b>Propiedades SHADOW (contrato con Domain 007)</b>: la entidad hija NO declara
/// <c>OrganizationId</c> ni <c>IncidentId</c> (la pertenencia al agregado es implícita — solo
/// existe vía raíz). Infrastructure las introduce como propiedades shadow
/// (<c>Guid</c> no nullable) que el repositorio rellena SIEMPRE desde la raíz:
/// <c>IncidentId</c> y <c>OrganizationId</c> al dar de alta un comentario nuevo
/// (<c>EfIncidentRepository.SaveChangesAsync</c>) y al materializar (columnas físicas
/// persistidas). Con la shadow <c>OrganizationId</c>, el filtro de tenant declarado en
/// <see cref="FixedfyDbContext.OnModelCreating"/> (ANTES de la convención, que no puede
/// construir su filtro por reflexión de propiedad CLR sobre shadow) acota TODA lectura;
/// <see cref="TenantModelConvention"/> aporta el índice mono-columna de aislamiento
/// (get-or-create, same contract que el resto del modelo).
/// </para>
/// <para>
/// <b>Sin FK</b> (plan §4, patrón 006): la validez del enlace comentario→incidencia es lógica
/// (el repositorio solo escribe comentarios de la raíz cargada del tenant, con el id leído en
/// la MISMA petición); sin navegación EF no hay columna FK generada por migración ni cascadas
/// sobre datos que jamás se borran físicamente. El índice
/// <c>(OrganizationId, IncidentId, CreatedAt)</c> cubre la lectura de la conversación
/// (plan §4) y lleva la columna de tenant primero (aislamiento).
/// </para>
/// <para>
/// <c>Body</c> se persiste con longitud ≤5000 (límite del VO <see cref="CommentBody"/>
/// replicado en columna, como Reference/Title en <see cref="IncidentConfiguration"/>); el
/// Markdown viaja tal cual (D2). Sin SQL de motor y sin value converters «extra»: los VOs usan
/// <c>HasConversion</c> al tipo proveedor (patrón 005/006).
/// </para>
/// </remarks>
public sealed class IncidentCommentConfiguration : IEntityTypeConfiguration<IncidentComment>
{
    /// <summary>Nombres de las propiedades shadow de enlaces (contrato interno de T3).</summary>
    internal const string IncidentIdShadowName = "IncidentId";
    internal const string OrganizationIdShadowName = TenantModelConvention.OrganizationIdPropertyName;

    public void Configure(EntityTypeBuilder<IncidentComment> builder)
    {
        builder.ToTable("IncidentComments");
        builder.HasKey(comment => comment.Id);

        builder.Property(comment => comment.Id)
            .HasConversion(id => id.Value, value => IncidentCommentId.From(value))
            .ValueGeneratedNever();

        // Sombras de enlace (ver remarks): no existen en Domain; el repositorio las estampa.
        builder.Property<Guid>(IncidentIdShadowName).IsRequired();
        builder.Property<Guid>(OrganizationIdShadowName).IsRequired();

        builder.Property(comment => comment.AuthorId)
            .HasConversion(actor => actor.Value, value => ActorId.From(value))
            .IsRequired();

        builder.Property(comment => comment.Body)
            .HasConversion(body => body.Value, value => CommentBody.Create(value).Value)
            .HasMaxLength(CommentBody.MaxLength)
            .IsRequired();

        builder.Property(comment => comment.IsInternal).IsRequired();
        builder.Property(comment => comment.CreatedAt).IsRequired();

        // Lectura de la conversación (US-4): por incidente del tenant, en orden temporal.
        builder.HasIndex(OrganizationIdShadowName, IncidentIdShadowName, nameof(IncidentComment.CreatedAt))
            .HasDatabaseName("IX_IncidentComments_OrganizationId_IncidentId_CreatedAt");
    }
}
