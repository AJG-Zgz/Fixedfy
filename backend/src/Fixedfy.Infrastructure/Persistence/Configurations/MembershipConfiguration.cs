using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Membership"/> (spec 003, §3; tarea T2/DB-01). Entidad hija de
/// <see cref="Organization"/> (la relación la configura <see cref="OrganizationConfiguration"/>;
/// sin navegación inversa). Declara la propiedad <c>OrganizationId</c>, por lo que
/// <see cref="TenantModelConvention"/> le aplica el filtro global de tenant y el índice de
/// aislamiento automáticamente (sin segundo mecanismo de filtro).
/// </summary>
/// <remarks>
/// El tipo de la propiedad es el VO <see cref="OrganizationId"/> con conversión a <c>Guid</c>: la
/// convención detecta la propiedad por nombre y por su conversor (tipo proveedor <c>Guid</c>),
/// construyendo el filtro enraizado en <c>FixedfyDbContext.CurrentTenantId</c> —el mismo contrato
/// verificado en 001 para entidades con <c>Guid</c>: sin contexto resuelto, cero filas.
/// </remarks>
public sealed class MembershipConfiguration : IEntityTypeConfiguration<Membership>
{
    public void Configure(EntityTypeBuilder<Membership> builder)
    {
        builder.ToTable("Memberships");
        builder.HasKey(membership => membership.Id);

        builder.Property(membership => membership.Id)
            .HasConversion(id => id.Value, value => MembershipId.From(value))
            .ValueGeneratedNever();

        builder.Property(membership => membership.OrganizationId)
            .HasConversion(id => id.Value, value => OrganizationId.From(value))
            .IsRequired();

        builder.Property(membership => membership.UserId)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .IsRequired();

        builder.Property(membership => membership.Role)
            .HasConversion(role => role.Value, value => Role.Create(value).Value)
            .HasMaxLength(RoleLength)
            .IsRequired();

        builder.Property(membership => membership.Status)
            .HasConversion(status => status.Value, value => MembershipStatus.Create(value).Value)
            .HasMaxLength(MembershipStatusLength)
            .IsRequired();

        builder.Property(membership => membership.PasswordChangeRequired).IsRequired();
        builder.Property(membership => membership.CreatedAt).IsRequired();
        builder.Property(membership => membership.ActivatedAt);

        // Spec 004 (H-08): instante de la desactivación (lo fija `Membership.Deactivate` con el
        // reloj inyectado; `Reactivate` lo limpia). Base del criterio del job de retención
        // (Deactivated ≥ Days, S-04).
        builder.Property(membership => membership.DeactivatedAt);

        // F-01: unicidad GLOBAL del usuario en el MVP (una única membership por usuario, árbitro
        // de la regla "email con membership en otra org → 409 EmailNotAvailable genérico").
        builder.HasIndex(membership => membership.UserId)
            .IsUnique()
            .HasDatabaseName("UX_Memberships_UserId");

        // H-10 (ARCH-01): índice de apoyo del scan del job de retención — el criterio filtra
        // `Status = 'Deactivated'` y evalúa `DeactivatedAt ≥ Days`: el compuesto evita el scan
        // completo de `Memberships`. Agnóstico (nada de INCLUDE/filtered-index de motor).
        builder.HasIndex(membership => new { membership.Status, membership.DeactivatedAt })
            .HasDatabaseName("IX_Memberships_Status_DeactivatedAt");

        // CO-010 (mismo criterio que RefreshTokens): Restrict impide borrar un usuario con
        // membership viva (el borrado RGPD pasa por gestionar la membership primero).
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(membership => membership.UserId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>Longitud de los nombres de rol admitidos ("TenantAdmin" es el más largo).</summary>
    private const int RoleLength = 32;

    /// <summary>Longitud de los nombres de estado admitidos ("Deactivated" es el más largo).</summary>
    private const int MembershipStatusLength = 16;
}
