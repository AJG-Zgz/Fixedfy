using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Category"/> (spec 005, §3; tarea T3). Raíz de taxonomía sin
/// entidades hijas: sin navegaciones ni FKs. Declara la propiedad <c>OrganizationId</c>
/// (no nullable, VO con conversión a <c>Guid</c>), por lo que
/// <see cref="TenantModelConvention"/> le aplica el filtro global de tenant y el índice de
/// aislamiento automáticamente (mismo patrón que <see cref="MembershipConfiguration"/>, spec
/// 003): NO se desactiva la convención ni se declara un segundo filtro.
/// </summary>
/// <remarks>
/// <para>
/// Unicidad por tenant (regla 2, D2): índice único <c>(OrganizationId, NameKey)</c> — árbitro
/// final ante carreras (semilla perezosa US-1, creaciones concurrentes US-3); la violación se
/// traduce a <c>CategoryNameConflictException</c> en el repositorio (H13, jamás un 500). El
/// <see cref="Category.NameKey"/> es la forma normalizada del <c>TaxonomyName</c> persistida
/// para poder indexar la comparación sin depender de collations del motor (dual-BD).
/// </para>
/// <para>
/// Sin SQL de motor y sin value converters "extra": los VOs usan <c>HasConversion</c> al tipo
/// proveedor (patrón de las configuraciones de 002/003); el snapshot registra los tipos
/// proveedor (misma restricción documental AUD-06/DB-01).
/// </para>
/// </remarks>
public sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories");
        builder.HasKey(category => category.Id);

        builder.Property(category => category.Id)
            .HasConversion(id => id.Value, value => CategoryId.From(value))
            .ValueGeneratedNever();

        builder.Property(category => category.OrganizationId)
            .HasConversion(id => id.Value, value => OrganizationId.From(value))
            .IsRequired();

        builder.Property(category => category.Name)
            .HasConversion(name => name.Value, value => TaxonomyName.Create(value).Value)
            .HasMaxLength(TaxonomyName.MaxLength)
            .IsRequired();

        builder.Property(category => category.NameKey)
            .HasMaxLength(TaxonomyName.MaxLength)
            .IsRequired();

        builder.Property(category => category.Description)
            .HasConversion(description => description!.Value, value => TaxonomyDescription.CreateOptional(value).Value)
            .HasMaxLength(TaxonomyDescription.MaxLength);

        builder.Property(category => category.IsActive).IsRequired();
        builder.Property(category => category.CreatedAt).IsRequired();
        builder.Property(category => category.UpdatedAt);

        // Regla 2 (D2): dos entradas del MISMO tenant no comparten NameKey (activa o inactiva,
        // "Software" y "software" colisionan porque comparten forma normalizada).
        builder.HasIndex(category => new { category.OrganizationId, category.NameKey })
            .IsUnique()
            .HasDatabaseName("UX_Categories_OrganizationId_NameKey");

        // Sin FK a Organizations (misma política de 003 para Membership): el índice de tenant de
        // la convención basta para el aislamiento; ninguna consulta de esta spec cruza a la
        // entidad tenant.
    }
}
