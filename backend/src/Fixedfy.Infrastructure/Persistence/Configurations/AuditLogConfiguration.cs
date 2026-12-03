using Fixedfy.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo EF del registro de auditoría de autenticación (spec 002).</summary>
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

        builder.HasIndex(log => new { log.TenantId, log.OccurredAt })
            .HasDatabaseName("IX_AuditLogs_TenantId_OccurredAt");
    }
}
