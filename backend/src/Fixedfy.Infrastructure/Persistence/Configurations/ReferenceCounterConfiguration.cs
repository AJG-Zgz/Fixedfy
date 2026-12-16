using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="ReferenceCounterRecord"/> (spec 006, plan §4; tarea T3).
/// Registro de Infrastructure (Application solo consume el puerto <c>IReferenceCounter</c>;
/// Domain.Ticketing no conoce persistencia, patrón <c>AuditLogRecord</c> de 002). La clave ES
/// <see cref="ReferenceCounterRecord.OrganizationId"/> (una fila por tenant), de modo que
/// <see cref="TenantModelConvention"/> le aplica el filtro global y el índice de aislamiento
/// por declarar la propiedad <c>OrganizationId</c> no nullable: NO se desactiva la convención
/// ni se declara un segundo filtro (el índice mono-columna es redundante con la PK — get-or-
/// create de la convención, uniforme con el resto del modelo).
/// </summary>
/// <remarks>
/// <see cref="ReferenceCounterRecord.Version"/> lleva el token de concurrencia optimista
/// (patrón <c>RefreshToken.Version</c> de 003) para mutaciones FUTURAS por change tracker. El
/// incremento ATÓMICO de la creación (<c>EfReferenceCounter.TryIncrementAsync</c>) es una única
/// sentencia <c>ExecuteUpdate</c> que incrementa <c>LastNumber</c> y <c>Version</c> en la MISMA
/// pasada — sin read-modify-write, sin token que chequear: dos transacciones concurrentes se
/// serializan en el candado de fila del UPDATE (Postgres/SQL Server) y devuelven SIEMPRE
/// valores consecutivos; la defensa final de la unicidad es además el índice único
/// <c>(OrganizationId, Reference)</c> de <c>Incidents</c> (D1).
/// </remarks>
public sealed class ReferenceCounterConfiguration : IEntityTypeConfiguration<ReferenceCounterRecord>
{
    public void Configure(EntityTypeBuilder<ReferenceCounterRecord> builder)
    {
        builder.ToTable("ReferenceCounters");
        builder.HasKey(counter => counter.OrganizationId);

        builder.Property(counter => counter.LastNumber).IsRequired();

        // CO-patrón 003: revisión optimista para mutaciones por change tracker (el UPDATE
        // atómico de la creación incrementa la versión por sí mismo, ver remarks).
        builder.Property(counter => counter.Version).IsConcurrencyToken();
    }
}
