using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Organization"/> (spec 003, §3; tarea T2/DB-01).
/// Tabla <c>Organizations</c> con el convenio de la migración <c>AddIdentitySchema</c>
/// (nombres PascalCase). <b>La entidad NO declara <c>OrganizationId</c></b>: es la entidad
/// tenant raíz, de modo que <see cref="TenantModelConvention"/> no la filtra (decisión 9/H1 del
/// design: su lectura es lookup por slug/id del provisioning y del resolver pre-autenticación).
/// La unicidad GLOBAL del slug (F-05) la arbitra el índice único, no el dominio.
/// </summary>
public sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.ToTable("Organizations");
        builder.HasKey(organization => organization.Id);

        builder.Property(organization => organization.Id)
            .HasConversion(id => id.Value, value => OrganizationId.From(value))
            .ValueGeneratedNever();

        builder.Property(organization => organization.Name)
            .HasMaxLength(Organization.NameMaxLength)
            .IsRequired();

        builder.Property(organization => organization.Slug)
            .HasConversion(slug => slug.Value, value => Slug.Create(value).Value)
            .HasMaxLength(Slug.MaxLength)
            .IsRequired();

        builder.Property(organization => organization.IsActive).IsRequired();
        builder.Property(organization => organization.CreatedAt).IsRequired();

        // Los eventos de dominio se despachan en Application; jamás se persisten.
        builder.Ignore(organization => organization.DomainEvents);

        // F-05: slug único GLOBAL. La carrera de provisioning la resuelve la restricción de BD
        // (constraint → 409 SlugTaken, nunca 500; H13).
        builder.HasIndex(organization => organization.Slug)
            .IsUnique()
            .HasDatabaseName("UX_Organizations_Slug");

        // Entidad hija: la colección privada `_memberships` es la ÚNICA vía de mutación (solo la
        // raíz la toca); EF accede por el campo backing, nunca por la propiedad de solo lectura.
        // Sin navegación inversa en <see cref="Membership"/> (el enlace es el escalar
        // OrganizationId): el borrado de una organización con miembros queda RESTRICT.
        builder.HasMany(organization => organization.Memberships)
            .WithOne()
            .HasForeignKey(membership => membership.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Navigation(organization => organization.Memberships)
            .HasField("_memberships")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
