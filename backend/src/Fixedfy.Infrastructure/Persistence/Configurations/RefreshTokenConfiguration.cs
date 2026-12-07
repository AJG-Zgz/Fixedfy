using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo EF agnóstico de <see cref="RefreshToken"/> (spec 002).</summary>
public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("RefreshTokens");
        builder.HasKey(token => token.Id);

        builder.Property(token => token.Id)
            .HasConversion(id => id.Value, value => RefreshTokenId.From(value))
            .ValueGeneratedNever();

        builder.Property(token => token.UserId)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .IsRequired();

        builder.Property(token => token.TenantId).IsRequired();
        builder.Property(token => token.TokenHash).HasMaxLength(64).IsRequired();
        builder.Property(token => token.PreviousTokenHash).HasMaxLength(64);
        builder.Property(token => token.ExpiresAt).IsRequired();
        builder.Property(token => token.CreatedAt).IsRequired();
        builder.Property(token => token.RevokedAt);
        builder.Property(token => token.RevokedReason).HasMaxLength(64);
        builder.Property(token => token.IpAddress).HasMaxLength(64);
        builder.Property(token => token.UserAgent).HasMaxLength(512);

        // CO-004 (triage 8.2): revisión optimista; la rotación condicional la garantiza EF en
        // cualquier motor (UPDATE ... WHERE Version = leída) sin dependencias de motor.
        builder.Property(token => token.Version).IsConcurrencyToken();

        builder.HasIndex(token => token.TokenHash)
            .IsUnique()
            .HasDatabaseName("IX_RefreshTokens_TokenHash");

        builder.HasIndex(token => token.UserId)
            .HasDatabaseName("IX_RefreshTokens_UserId");

        // CO-010 (triage 8.2): integridad referencial real. Restrict impide borrar un usuario con
        // tokens vivos (el borrado RGPD de usuarios pasa por revocar/eliminar tokens primero).
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
