using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Priority"/> (spec 005, §3; tarea T3). Mismo patrón y
/// mismas garantías que <see cref="CategoryConfiguration"/>: raíz sin hijas,
/// <c>OrganizationId</c> no nullable que activa <see cref="TenantModelConvention"/> (filtro
/// global + índice de aislamiento, sin segundo mecanismo), índice único
/// <c>(OrganizationId, NameKey)</c> como árbitro final de la unicidad (regla 2, D2) y sin SQL
/// específico de motor. Añade <c>SortOrder</c> (int 1..100, base del orden de presentación
/// US-2; los empates los rompe Application por <c>NameKey</c>, no la BD).
/// </summary>
public sealed class PriorityConfiguration : IEntityTypeConfiguration<Priority>
{
    public void Configure(EntityTypeBuilder<Priority> builder)
    {
        builder.ToTable("Priorities");
        builder.HasKey(priority => priority.Id);

        builder.Property(priority => priority.Id)
            .HasConversion(id => id.Value, value => PriorityId.From(value))
            .ValueGeneratedNever();

        builder.Property(priority => priority.OrganizationId)
            .HasConversion(id => id.Value, value => OrganizationId.From(value))
            .IsRequired();

        builder.Property(priority => priority.Name)
            .HasConversion(name => name.Value, value => TaxonomyName.Create(value).Value)
            .HasMaxLength(TaxonomyName.MaxLength)
            .IsRequired();

        builder.Property(priority => priority.NameKey)
            .HasMaxLength(TaxonomyName.MaxLength)
            .IsRequired();

        builder.Property(priority => priority.SortOrder)
            .HasConversion(sortOrder => sortOrder.Value, value => SortOrder.Create(value).Value)
            .IsRequired();

        builder.Property(priority => priority.IsActive).IsRequired();
        builder.Property(priority => priority.CreatedAt).IsRequired();
        builder.Property(priority => priority.UpdatedAt);

        builder.HasIndex(priority => new { priority.OrganizationId, priority.NameKey })
            .IsUnique()
            .HasDatabaseName("UX_Priorities_OrganizationId_NameKey");
    }
}
