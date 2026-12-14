using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF del registro de auditoría de autenticación (spec 002).
/// </summary>
/// <remarks>
/// <para>
/// Aislamiento (AUD-05/DB-02, spec 003): la entidad usa <c>TenantId</c> (nullable: hay eventos
/// sin organización resuelta) y NO activa <see cref="TenantModelConvention"/> (que se dispara
/// por la propiedad <c>OrganizationId</c>). El filtro global de tenant para esta entidad se
/// declara EXPLÍCITAMENTE en <see cref="FixedfyDbContext.OnModelCreating"/>, enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c> con el mismo contrato nullable (guarda
/// <c>IS NOT NULL</c>, CR-P1) que la convención: una fila con <c>TenantId</c> nulo no pertenece
/// a ninguna organización y jamás es visible por consultas.
/// </para>
/// <para>
/// NOTA de snapshot/Designer (AUD-06/DB-01): los query filters NO se serializan al snapshot de
/// migraciones (limitación de EF; ver comentario en el snapshot). El filtro de esta entidad
/// vive SOLO en el modelo runtime — ver tests de aislamiento en
/// <c>AuditLogIsolationTests</c>.
/// </para>
/// </remarks>
public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLogRecord>
{
    public void Configure(EntityTypeBuilder<AuditLogRecord> builder)
    {
        builder.ToTable("AuditLogs");
        builder.HasKey(log => log.Id);

        builder.Property(log => log.Action).HasMaxLength(64).IsRequired();
        builder.Property(log => log.Entity).HasMaxLength(64).IsRequired();
        builder.Property(log => log.EntityId).HasMaxLength(64);
        builder.Property(log => log.Diff).HasMaxLength(2048);
        builder.Property(log => log.OccurredAt).IsRequired();

        // S-02 (spec 004): metadatos de red de las entradas nuevas; nullable — los históricos
        // (filas previas a la migración `AddTwoFactorAndRetention`) quedan NULL. La captura es
        // de BE-02/BE-03; aquí solo el mapeo (columnas aditivas, sin backfill de datos).
        builder.Property(log => log.IpAddress).HasMaxLength(64);
        builder.Property(log => log.UserAgent).HasMaxLength(512);

        builder.HasIndex(log => new { log.TenantId, log.OccurredAt })
            .HasDatabaseName("IX_AuditLogs_TenantId_OccurredAt");
    }
}
