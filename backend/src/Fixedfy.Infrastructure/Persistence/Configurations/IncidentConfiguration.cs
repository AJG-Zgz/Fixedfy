using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Incident"/> (specs 006 §3 y 007 §3; tareas T3 de 006 y T3 de
/// 007). Raíz del agregado SIN FKs: sin relación con taxonomía ni con Users (integridad lógica,
/// plan §4; el ActorId es un Guid opaco y el email se resuelve por join en lectura con
/// <c>EfIncidentReadEnricher</c>). 007 añade <c>AssignedTo</c>/<c>AssignedAt</c> y excluye la
/// navegación de la entidad hija <see cref="IncidentComment"/> (mapeo standalone sin FK, ver
/// <see cref="IncidentCommentConfiguration"/>). Declara la propiedad
/// <c>OrganizationId</c> (no nullable, VO con conversión a <c>Guid</c>), por lo que
/// <see cref="TenantModelConvention"/> le aplica el filtro global de tenant y el índice de
/// aislamiento automáticamente (mismo patrón que <see cref="CategoryConfiguration"/>, spec
/// 005): NO se desactiva la convención ni se declara un segundo filtro.
/// </summary>
/// <remarks>
/// <para>
/// Unicidad por tenant (D1, regla 2): índice único <c>(OrganizationId, Reference)</c> — árbitro
/// FINAL ante carreras de creación (el contador atómico es la primera defensa); la violación se
/// traduce a <c>ReferenceConflictException</c> en el repositorio (jamás un 500 crudo).
/// </para>
/// <para>
/// <b>Sin FK</b> a <c>Categories</c>/<c>Priorities</c> ni a <c>Organizations</c>/<c>Users</c>
/// (plan §4): la integridad de la taxonomía es LÓGICA (validación activa+tenant en Application,
/// D6) y evita cascadas sobre datos que jamás se borran físicamente (D2 de 005); el
/// <c>ActorId</c> es un Guid OPACO (Domain.Ticketing no referencia a Identity, §3) y el email
/// se resuelve por join en lectura (<c>EfIncidentReadEnricher</c>).
/// </para>
/// <para>
/// <c>DescriptionMarkdown</c> se persiste SIN longitud de columna (nvarchar(max)/text): el
/// límite ≤10.000 es un invariante del VO <c>IncidentDescription</c> (D2, contenido libre).
/// </para>
/// <para>
/// Sin SQL de motor y sin value converters "extra": los VOs usan <c>HasConversion</c> al tipo
/// proveedor (patrón de las configuraciones de 002/003/005); el snapshot registra los tipos
/// proveedor (misma restricción documental AUD-06/DB-01).
/// </para>
/// </remarks>
public sealed class IncidentConfiguration : IEntityTypeConfiguration<Incident>
{
    /// <summary>
    /// Longitud de columna de la referencia: 16 con margen sobre
    /// <see cref="Reference.MaxLength"/> (14 = prefijo + 10 dígitos), per plan 006 §4
    /// («nvarchar ≤16»); el VO sigue siendo la autoridad de forma.
    /// </summary>
    public const int ReferenceMaxLength = 16;

    /// <summary>Longitud de columna del estado (<c>IncidentStatus.Value</c>; solo «Open» en 006).</summary>
    public const int StatusMaxLength = 20;

    public void Configure(EntityTypeBuilder<Incident> builder)
    {
        builder.ToTable("Incidents");
        builder.HasKey(incident => incident.Id);

        builder.Property(incident => incident.Id)
            .HasConversion(id => id.Value, value => IncidentId.From(value))
            .ValueGeneratedNever();

        builder.Property(incident => incident.OrganizationId)
            .HasConversion(id => id.Value, value => OrganizationId.From(value))
            .IsRequired();

        builder.Property(incident => incident.Reference)
            .HasConversion(reference => reference.Value, value => Reference.Create(value).Value)
            .HasMaxLength(ReferenceMaxLength)
            .IsRequired();

        builder.Property(incident => incident.Title)
            .HasConversion(title => title.Value, value => IncidentTitle.Create(value).Value)
            .HasMaxLength(IncidentTitle.MaxLength)
            .IsRequired();

        builder.Property(incident => incident.DescriptionMarkdown)
            .HasConversion(description => description.Value, value => IncidentDescription.Create(value).Value)
            .IsRequired();

        builder.Property(incident => incident.CategoryId)
            .HasConversion(id => id.Value, value => CategoryId.From(value))
            .IsRequired();

        builder.Property(incident => incident.PriorityId)
            .HasConversion(id => id.Value, value => PriorityId.From(value))
            .IsRequired();

        builder.Property(incident => incident.Status)
            .HasConversion(status => status.Value, value => ParseStatus(value))
            .HasMaxLength(StatusMaxLength)
            .IsRequired();

        builder.Property(incident => incident.CreatedBy)
            .HasConversion(actor => actor.Value, value => ActorId.From(value))
            .IsRequired();

        // Ciclo de vida 007: asignado (Guid opaco, VO con conversión a Guid — nullable: null =
        // sin asignar) e instante de la asignación. Sin FK a Users (ActorId opaco, D8: el email
        // se resuelve por join en lectura con EfIncidentReadEnricher).
        builder.Property(incident => incident.AssignedTo)
            .HasConversion(actor => actor!.Value, value => ActorId.From(value));

        builder.Property(incident => incident.AssignedAt);

        builder.Property(incident => incident.CreatedAt).IsRequired();
        builder.Property(incident => incident.UpdatedAt);

        // Ciclo de vida 007: la conversación es una colección de la ENTIDAD HIJA
        // IncidentComment, mapeada standalone SIN relación EF (sin FK, integridad lógica,
        // plan §4 — ver IncidentCommentConfiguration). La navegación de solo lectura se
        // excluye del modelo: EF la descartaría como navegación con FK shadow + constraint de
        // BD; la persistencia/lectura de los comentarios pasa por el repositorio, que hidrata
        // el campo privado `_comments` al cargar y da de alta las nuevas al guardar (AGENTS §2:
        // las hijas solo vía raíz). Sin esta exclusión EF crearía la relación por convención
        // y con ella la FK física prohibida por plan §4.
        builder.Ignore(incident => incident.Comments);

        // 008: los adjuntos son la SEGUNDA colección de la raíz (entidad hija Attachment,
        // mapeada standalone SIN relación EF — sin FK, integridad lógica, plan §4, ver
        // AttachmentConfiguration). Misma exclusión que la conversación: sin ella EF crearía la
        // relación por convención y con ella la FK física prohibida por plan §4; el repositorio
        // hidrata el campo privado `_attachments` al cargar y da de alta las nuevas al guardar.
        builder.Ignore(incident => incident.Attachments);

        // Regla 2 (D1): dos incidentes del MISMO tenant no comparten Reference. Árbitro final
        // de la unicidad ante carreras (el repositorio traduce la violación del índice).
        builder.HasIndex(incident => new { incident.OrganizationId, incident.Reference })
            .IsUnique()
            .HasDatabaseName("UX_Incidents_OrganizationId_Reference");

        // Consulta de la lista (US-2): el handler ordena en memoria por CreatedAt DESC (dual-BD,
        // sin collations del motor); el índice cubre el filtro por tenant + ventana temporal.
        builder.HasIndex(incident => new { incident.OrganizationId, incident.CreatedAt })
            .HasDatabaseName("IX_Incidents_OrganizationId_CreatedAt");

        // Sin FK a Organizations (misma política de 003/005): el índice de tenant de la
        // convención basta para el aislamiento; ninguna consulta de esta spec cruza a la
        // entidad tenant.
    }

    /// <summary>
    /// Materialización del estado persistido (máquina D5 de 007: 4 valores legales).
    /// <see cref="IncidentStatus"/> no expone fábrica por string — D5: fuera del ensamblado solo
    /// existen los cuatro singletons; el conversor resuelve por valor. Un valor desconocido en
    /// BD es dato corrupto y se falla explícitamente (nunca silenciosamente a un estado falso).
    /// </summary>
    private static IncidentStatus ParseStatus(string value) =>
        value switch
        {
            IncidentStatus.OpenValue => IncidentStatus.Open,
            IncidentStatus.InProgressValue => IncidentStatus.InProgress,
            IncidentStatus.ResolvedValue => IncidentStatus.Resolved,
            IncidentStatus.ClosedValue => IncidentStatus.Closed,
            _ => throw new InvalidOperationException(
                $"Unknown incident status '{value}' (legal values: Open, InProgress, Resolved, Closed — spec 007 D5)."),
        };
}
