using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="RecoveryCode"/> (spec 004, §3; tarea DB-01). Entidad hija de
/// <see cref="User"/>: la relación (FK <c>UserId</c>, CASCADE, delete-orphan, carga selectiva
/// por campo) la configura <see cref="UserConfiguration"/> desde la raíz. No declara
/// <c>OrganizationId</c>: el aislamiento de tenant no aplica a datos de identidad (mismo
/// criterio que <c>Users</c>/<c>RefreshTokens</c>).
/// </summary>
public sealed class RecoveryCodeConfiguration : IEntityTypeConfiguration<RecoveryCode>
{
    /// <summary>
    /// Longitud del hash del código: HMAC-SHA256 (D6) en hexadecimal son 64 caracteres; se deja
    /// margen a 128 por si la codificación de BE-02 usa Base64/otra forma (el hash nunca es el
    /// código en claro; el VO no existe — es un escalar opaco transportado por la raíz).
    /// </summary>
    private const int HashLength = 128;

    public void Configure(EntityTypeBuilder<RecoveryCode> builder)
    {
        builder.ToTable("RecoveryCodes");
        builder.HasKey(code => code.Id);

        builder.Property(code => code.Id)
            .HasConversion(id => id.Value, value => RecoveryCodeId.From(value))
            .ValueGeneratedNever();

        builder.Property(code => code.UserId)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .IsRequired();

        builder.Property(code => code.Hash)
            .HasMaxLength(HashLength)
            .IsRequired();

        builder.Property(code => code.CreatedAt).IsRequired();

        // S-05: consumo atómico del código ante dos verify paralelos. <see cref="RecoveryCode.UsedAt"/>
        // es token de concurrencia (decisión documentada; la alternativa "UPDATE … WHERE
        // UsedAt IS NULL" a mano quedó descartada: es SQL crudo y la EF ya la emite por la
        // revisión optimista): el primer <c>SaveChanges</c> persiste `UsedAt = now`, el segundo
        // —con original `NULL`— produce `WHERE UsedAt IS NULL` sin filas afectadas y EF lanza
        // <c>DbUpdateConcurrencyException</c>. EF traduce el predicado `= NULL` del original a
        // `IS NULL` en cada motor (agnóstico, probado en Sqlite + dual-BD).
        builder.Property(code => code.UsedAt).IsConcurrencyToken();

        // Escaneo por usuario (login con código, regeneración en bloque, export US-6).
        builder.HasIndex(code => code.UserId)
            .HasDatabaseName("IX_RecoveryCodes_UserId");
    }
}
