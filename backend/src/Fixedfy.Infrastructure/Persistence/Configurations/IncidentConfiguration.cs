using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Incident"/> (spec 006, plan §4; tarea T3). Raíz del
/// ticketing sin entidades hijas en 006: sin navegaciones ni FKs. Declara la propiedad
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

        builder.Property(incident => incident.CreatedAt).IsRequired();
        builder.Property(incident => incident.UpdatedAt);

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
    /// Materialización del estado persistido. En 006 el único valor legal es <c>Open</c>
    /// (<see cref="IncidentStatus"/> no expone fábrica por string — D5); 007 añadirá los
    /// estados de transición y extenderá ESTE conversor. Un valor desconocido en BD es dato
    /// corrupto y se falla explícitamente (nunca silenciosamente a un estado falso).
    /// </summary>
    private static IncidentStatus ParseStatus(string value) =>
        value == IncidentStatus.OpenValue
            ? IncidentStatus.Open
            : throw new InvalidOperationException(
                $"Unknown incident status '{value}' (spec 006 persists only '{IncidentStatus.OpenValue}').");
}
