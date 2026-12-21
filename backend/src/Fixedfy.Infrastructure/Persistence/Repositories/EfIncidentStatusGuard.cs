using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Guardia de estado de la transición (spec 007 US-1; implementa el puerto exacto
/// <see cref="IIncidentStatusGuard"/>). Persiste la transición del agregado como UNA sentencia
/// <c>ExecuteUpdate</c> de EF (SQL parametrizado y citado que cada proveedor traduce — sin SQL
/// crudo ni sintaxis de motor, AGENTS §4) con la CONDICIÓN de que la fila SIGA en el estado de
/// origen:
/// <c>UPDATE Incidents SET Status = @nuevo, UpdatedAt = @ahora WHERE Id = @id AND
/// OrganizationId = @org AND Status = @from</c> — patrón 004/006 (verificación de filas
/// afectadas; el puerto documenta el contrato).
/// </summary>
/// <remarks>
/// <para>
/// <b>Elección de patrón (ratificada en T3)</b>: <c>ExecuteUpdate</c> condicional y NO
/// rowversion. Razones: (1) el caso de uso solo muta <c>Status</c> + <c>UpdatedAt</c> (contrato
/// del puerto) — una sentencia condicional lo resuelve sin una columna de versión nueva en
/// <c>Incidents</c> (la migración de 007 es estrictamente aditiva de ciclo de vida; añadir
/// <c>rowversion</c> habría tocado la tabla existente con backfill de tokens); (2) portabilidad
/// dual-BD: <c>ExecuteUpdate</c> se traduce a UPDATE…WHERE parametrizado por Postgres y SQL
/// Server por igual; (3) es el patrón ya probado de 004/006 para arbitrar carreras.
/// </para>
/// <para>
/// <b>Sin doble UPDATE ni revertido posterior</b>: <c>ExecuteUpdate</c> actúa sobre BD al margen
/// del change tracker, que sigue sosteniendo el agregado como <c>Modified</c> con el estado
/// nuevo en curso. Tras 1 fila afectada la entrada se realinea como <c>Unchanged</c>
/// (original := actual = estado YA persistido): un <c>SaveChangesAsync</c> posterior del mismo
/// contexto (o el dispose del scoped) jamás reescribiría la fila ni revertiría el estado. Con 0
/// filas (conflicto paralelo o fila ya no en <paramref name="expectedFrom"/>) NADA se persiste y
/// la entrada mutada se desacopla para que ningún save posterior escriba la transición
/// rechazada; el handler responde el MISMO 409 <c>Incident.InvalidTransition</c> que la máquina
/// y NO publica eventos (nada ocurrió).
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: la condición incluye SIEMPRE la organización del
/// agregado Y el filtro global de la convención (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) sigue aplicándose a la sentencia (sin
/// <c>IgnoreQueryFilters</c>). Con un contexto SIN tenant resuelto el UPDATE pliega a cero
/// filas → <see langword="false"/> (fail-closed: jamás se transiciona cross-tenant).
/// </para>
/// <para>
/// <b>Eventos</b>: los eventos de dominio del agregado NO se publican aquí — el handler solo
/// publica si el guard devuelve <see langword="true"/> (ver doc del puerto).
/// </para>
/// </remarks>
public sealed class EfIncidentStatusGuard(FixedfyDbContext dbContext) : IIncidentStatusGuard
{
    public async Task<bool> SaveWithStatusGuardAsync(Incident incident, IncidentStatus expectedFrom, CancellationToken cancellationToken = default)
    {
        Guid organization = incident.OrganizationId;

        var affected = await dbContext.Incidents
            .Where(row => row.Id == incident.Id
                && row.OrganizationId == organization
                && row.Status == expectedFrom)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(row => row.Status, incident.Status)
                    .SetProperty(row => row.UpdatedAt, incident.UpdatedAt),
                cancellationToken);

        var entry = dbContext.Entry(incident);

        if (affected == 1)
        {
            // Alineación del change tracker con el estado YA persistido: original := actual
            // (estado nuevo + UpdatedAt) sin segunda escritura. Una entrada
            // Detached (agregado no cargado por este contexto) no se toca: no hay nada que
            // realinear.
            //
            // CORRECCIÓN T4b (bug real detectado por los tests dual-BD de Api, specs/007):
            // asignar State=Unchanged DIRECTAMENTE hace que EF Core rechace las modificaciones
            // en memoria (restaura current := original), revirtiendo el agregado YA mutado — el
            // handler devolvía en el cuerpo 200 el estado ANTERIOR y el diff de auditoría salía
            // {from,to} idéntico, aunque la fila en BD sí quedaba persistida por el ExecuteUpdate.
            // La alineación correcta es copiar PRIMERO los valores actuales (ya persistidos) a los
            // originales y DESPUÉS marcar Unchanged: current := original ya no altera nada y
            // ningún SaveChanges posterior del mismo contexto reescribe la fila (mismo
            // comportamiento observable que el test Guard_Success_PersistsTransition_
            // AndTrackerAlignmentPreventsRevert de Infrastructure.Tests).
            if (entry.State != EntityState.Detached)
            {
                entry.OriginalValues.SetValues(entry.CurrentValues);
                entry.State = EntityState.Unchanged;
            }

            return true;
        }

        // 0 filas: conflicto paralelo (u org cruzada / fila ausente) — NADA se persistió;
        // desacoplar la mutación en curso para que ningún save posterior del contexto
        // escribiera la transición rechazada (higiene, simétrica al rollback del repositorio).
        if (entry.State == EntityState.Modified)
        {
            entry.State = EntityState.Detached;
        }

        return false;
    }
}
