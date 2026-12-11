using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo EF agnóstico de <see cref="User"/> (spec 002).</summary>
public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(user => user.Id);

        builder.Property(user => user.Id)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .ValueGeneratedNever();

        builder.Property(user => user.Email)
            .HasConversion(email => email.Value, value => Email.Create(value).Value)
            .HasMaxLength(254)
            .IsRequired();

        builder.Property(user => user.PasswordHash)
            .HasConversion(hash => hash.Value, value => PasswordHash.CreateFromHash(value))
            .HasMaxLength(512)
            .IsRequired();

        // Spec 003, ola 2 (H4): la columna `Users.TenantId` ha sido RETIRADA (migración
        // `RemoveUserTenantId`). El tenant activo vive en `Membership` (D4); el filtro global de
        // la convención nunca aplicó a Users (no declara OrganizationId).
        builder.Property(user => user.IsActive).IsRequired();
        builder.Property(user => user.AccessFailedCount).IsRequired();
        builder.Property(user => user.LockoutEnd);
        builder.Property(user => user.CreatedAt).IsRequired();
        builder.Property(user => user.LastLoginAt);

        builder.Ignore(user => user.DomainEvents);

        // CO-006 (triage 8.2): unicidad GLOBAL del email. El índice compuesto (Email, TenantId)
        // dejaba un hueco: con TenantId NULL (o distinto) el mismo email admitía varias filas,
        // rompiendo la derivación de tenant en el login pre-autenticación (design §3).
        builder.HasIndex(user => user.Email)
            .IsUnique()
            .HasDatabaseName("UX_Users_Email");
    }
}
