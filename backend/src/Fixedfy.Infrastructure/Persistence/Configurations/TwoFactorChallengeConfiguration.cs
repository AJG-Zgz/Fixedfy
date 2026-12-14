using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="TwoFactorChallenge"/> (spec 004, §3; tarea DB-01). Entidad
/// hija de <see cref="User"/>: la relación (FK <c>UserId</c>, CASCADE, delete-orphan, carga
/// selectiva por campo) la configura <see cref="UserConfiguration"/> desde la raíz. Esta clase
/// define propiedades, tokens de concurrencia e índices de la tabla
/// <c>TwoFactorChallenges</c>. No declara <c>OrganizationId</c>: el aislamiento de tenant no
/// aplica a datos de identidad (mismo criterio que <c>Users</c>/<c>RefreshTokens</c>).
/// </summary>
public sealed class TwoFactorChallengeConfiguration : IEntityTypeConfiguration<TwoFactorChallenge>
{
    /// <summary>
    /// Longitud del hash del token de challenge: SHA-256 en hexadecimal (lo calcula
    /// Application/Infrastructure, S-07; 32 bytes → 64 caracteres, calado con
    /// <c>RefreshToken.TokenHash</c> de 002).
    /// </summary>
    private const int TokenHashLength = 64;

    public void Configure(EntityTypeBuilder<TwoFactorChallenge> builder)
    {
        builder.ToTable("TwoFactorChallenges");
        builder.HasKey(challenge => challenge.Id);

        builder.Property(challenge => challenge.Id)
            .HasConversion(id => id.Value, value => TwoFactorChallengeId.From(value))
            .ValueGeneratedNever();

        builder.Property(challenge => challenge.UserId)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .IsRequired();

        builder.Property(challenge => challenge.TokenHash)
            .HasMaxLength(TokenHashLength)
            .IsRequired();

        builder.Property(challenge => challenge.ExpiresAt).IsRequired();
        builder.Property(challenge => challenge.CreatedAt).IsRequired();

        // H-06/S-05: el incremento de <see cref="TwoFactorChallenge.FailedCount"/> ante dos
        // verify PARALELOS debe ser atómico. Decisión (documentada): <c>FailedCount</c> ES el
        // token de concurrencia (columna de versión lógica, sin columna extra y sin ajustar el
        // dominio): EF emite `UPDATE … SET FailedCount = @new WHERE Id = @id AND FailedCount =
        // @original` — la segunda escritura concurrente no afecta filas y EF lanza
        // <c>DbUpdateConcurrencyException</c>. Es el mismo mecanismo (revisión optimista
        // arbritrada por EF en CUALQUIER motor) que <c>RefreshToken.Version</c> (002) y
        // <c>RecoveryCode.UsedAt</c>, sin `rowversion` (SQL Server) ni `xmin` (Postgres).
        // Único camino de mutación de un challenge existente: <c>RecordFailure</c> (el
        // reemplazo del challenge activo es DELETE del viejo + INSERT del nuevo), por lo que el
        // token no introduce conflictos espurios.
        builder.Property(challenge => challenge.FailedCount)
            .IsRequired()
            .IsConcurrencyToken();

        // Regla §6-1: el hash del token es el árbitro global del challenge activo (la carrera
        // de dos logins paralelos la resuelve la restricción de BD, igual que el slug, H13).
        builder.HasIndex(challenge => challenge.TokenHash)
            .IsUnique()
            .HasDatabaseName("UX_TwoFactorChallenges_TokenHash");

        // Escaneo por usuario del job de limpieza de challenges expirados y las consultas del
        // flujo verify (el índice UNIQUE de TokenHash solo sirve al lookup por hash).
        builder.HasIndex(challenge => challenge.UserId)
            .HasDatabaseName("IX_TwoFactorChallenges_UserId");
    }
}
