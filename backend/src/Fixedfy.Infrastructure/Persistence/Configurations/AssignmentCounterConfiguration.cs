using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="AssignmentCounterRecord"/> (spec 007, plan §4; tarea T3).
/// Registro de Infrastructure (Application solo consume el puerto <c>IAssignmentCounter</c>;
/// Domain.Ticketing no conoce persistencia, patrón <c>ReferenceCounterConfiguration</c> de 006).
/// La clave ES la pareja <c>(OrganizationId, CategoryId)</c> — una fila por categoría del
/// tenant — de modo que <see cref="TenantModelConvention"/> le aplica el filtro global y el
/// índice de aislamiento por declarar la propiedad <c>OrganizationId</c> no nullable (primera
/// columna de la PK compuesta): NO se desactiva la convención ni se declara un segundo filtro
/// (el índice mono-columna es redundante con la PK — get-or-create, uniforme con el modelo).
/// </summary>
/// <remarks>
/// <see cref="AssignmentCounterRecord.Version"/> lleva el token de concurrencia optimista
/// (patrón <c>ReferenceCounterRecord.Version</c> de 006) para mutaciones FUTURAS por change
/// tracker. El incremento ATÓMICO de la asignación round-robin
/// (<c>EfAssignmentCounter.NextAsync</c>) es una única sentencia <c>ExecuteUpdate</c> que
/// incrementa <c>LastNumber</c> y <c>Version</c> en la MISMA pasada — sin read-modify-write:
/// dos transacciones concurrentes se serializan en el candado de fila del UPDATE
/// (Postgres/SQL Server) y consumen índices SIEMPRE distintos.
/// </remarks>
public sealed class AssignmentCounterConfiguration : IEntityTypeConfiguration<AssignmentCounterRecord>
{
    public void Configure(EntityTypeBuilder<AssignmentCounterRecord> builder)
    {
        builder.ToTable("AssignmentCounters");
        builder.HasKey(counter => new { counter.OrganizationId, counter.CategoryId });

        builder.Property(counter => counter.LastNumber).IsRequired();

        // CO-patrón 003/006: revisión optimista para mutaciones por change tracker (el UPDATE
        // atómico del round-robin incrementa la versión por sí mismo, ver remarks).
        builder.Property(counter => counter.Version).IsConcurrencyToken();
    }
}
