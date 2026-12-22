using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Guardia de asignación (spec 017, BE-INTEG-01; implementa el puerto exacto
/// <see cref="IIncidentAssigneeGuard"/>). Persiste la asignación del agregado como UNA sentencia
/// <c>ExecuteUpdate</c> de EF (SQL parametrizado que cada proveedor traduce — sin SQL crudo ni
/// sintaxis de motor, AGENTS §4) con la CONDICIÓN de que la fila SIGA sin asignar:
/// <c>UPDATE Incidents SET AssignedTo = @nuevo, AssignedAt = @ahora, UpdatedAt = @ahora
/// WHERE Id = @id AND OrganizationId = @org AND AssignedTo IS NULL</c> — el MISMO patrón
/// probado del <see cref="EfIncidentStatusGuard"/> de 007 (verificación de filas afectadas).
/// </summary>
/// <remarks>
/// <para>
/// <b>Patrón</b>: <c>ExecuteUpdate</c> condicional y NO rowversion, por las MISMAS razones
/// documentadas del guard de estado (el caso de uso solo muta los 3 campos de asignación;
/// portabilidad dual-BD; patrón ya probado 004/006/007 para arbitrar carreras). La carrera la
/// arbitra el MOTOR: el segundo <c>UPDATE</c> bloquea sobre el bloqueo de fila del primero y, al
/// reevaluar <c>AssignedTo IS NULL</c> tras su commit, pliega a 0 filas (Postgres y SQL Server).
/// </para>
/// <para>
/// <b>Sin doble UPDATE ni revertido posterior</b> (simétrico al status guard): tras 1 fila
/// afectada la entrada se realinea como <c>Unchanged</c> (original := actual = estado YA
/// persistido) para que ningún <c>SaveChangesAsync</c> posterior del mismo contexto (o el dispose
/// del scoped) reescriba la fila. Con 0 filas NADA se persiste y la entrada mutada se desacopla
/// para que ningún save posterior escriba la asignación rechazada; el handler responde el MISMO
/// 409 <c>Incident.AlreadyAssigned</c> que el invariante de Domain y NO publica eventos.
/// </para>
/// <para>
/// <b>Commit EXCLUSIVO del scope del caso de uso (spec 016, D2/T2)</b>: este guard YA NO
/// confirma la transacción ambiente — el <see cref="IUnitOfWork.BeginTransactionAsync"/> +
/// <see cref="ITransactionScope"/> es el ÚNICO punto de commit de la ruta transaccional (en la
/// asignación round-robin, <c>AssignIncidentCommand</c> abre el scope ANTES de consumir el
/// índice y lo confirma al final con <see cref="ITransactionScope.CommitAsync"/>). El
/// <c>ExecuteUpdate</c> corre DENTRO de la transacción del scope (el contador de round-robin
/// encuentra la transacción ya abierta y es no-op). Sin scope (uso directo fuera de la ruta de
/// 007), la persistencia queda sujeta a la transacción ambiente del contexto — que solo el
/// commit del caso de uso (UoW o scope) confirma; el dispose del scoped la deshace.
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: la condición incluye SIEMPRE la organización del
/// agregado Y el filtro global de la convención (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) sigue aplicándose a la sentencia (sin
/// <c>IgnoreQueryFilters</c>). Con un contexto SIN tenant resuelto el UPDATE pliega a cero
/// filas → <see langword="false"/> (fail-closed: jamás se asigna cross-tenant).
/// </para>
/// <para>
/// <b>Eventos</b>: los eventos de dominio del agregado NO se publican aquí — el handler solo
/// publica si el guard devuelve <see langword="true"/> (ver doc del puerto).
/// </para>
/// </remarks>
public sealed class EfIncidentAssigneeGuard(FixedfyDbContext dbContext) : IIncidentAssigneeGuard
{
    public async Task<bool> SaveWithAssigneeGuardAsync(Incident incident, CancellationToken cancellationToken = default)
    {
        Guid organization = incident.OrganizationId;

        var affected = await dbContext.Incidents
            .Where(row => row.Id == incident.Id
                && row.OrganizationId == organization
                && row.AssignedTo == null)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(row => row.AssignedTo, incident.AssignedTo)
                    .SetProperty(row => row.AssignedAt, incident.AssignedAt)
                    .SetProperty(row => row.UpdatedAt, incident.UpdatedAt),
                cancellationToken);

        var entry = dbContext.Entry(incident);

        if (affected == 1)
        {
            // Alineación del change tracker con el estado YA persistido (mismo mecanismo
            // CORREGIDO del status guard, ver su doc T4b): copiar primero los valores actuales
            // (ya persistidos) a los originales y DESPUÉS marcar Unchanged — asignar el estado
            // directamente restauraría current := original y revertiría el agregado YA mutado.
            // Una entrada Detached (agregado no cargado por este contexto) no se toca.
            if (entry.State != EntityState.Detached)
            {
                entry.OriginalValues.SetValues(entry.CurrentValues);
                entry.State = EntityState.Unchanged;
            }

            // SIN commit aquí (spec 016, D2/T2): el commit de la transacción del scope es
            // EXCLUSIVO del caso de uso (AssignIncidentCommand → ITransactionScope.CommitAsync);
            // este guard solo escribe dentro de ella (ExecuteUpdate + realineación del tracker).
            return true;
        }

        // 0 filas: conflicto paralelo (u org cruzada / fila ausente / ya asignada) — NADA se
        // persistió; desacoplar la mutación en curso para que ningún save posterior del
        // contexto escribiera la asignación rechazada (higiene, simétrica al status guard).
        if (entry.State == EntityState.Modified)
        {
            entry.State = EntityState.Detached;
        }

        return false;
    }
}
