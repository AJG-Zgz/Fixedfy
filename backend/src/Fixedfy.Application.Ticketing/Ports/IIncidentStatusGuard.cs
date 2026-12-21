using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Persistencia CON guardia de estado del agregado <see cref="Incident"/> (spec 007, US-1:
/// conflicto de transiciones paralelas). Puerto NUEVO y SEPARADO — deliberadamente NO añadido a
/// <see cref="IIncidentRepository"/> — por dos razones:
/// <list type="bullet">
/// <item><c>EfIncidentRepository</c> (T3 de 006, ya en Infrastructure) implementa el contrato
/// EXACTO de <see cref="IIncidentRepository"/>; extender la interfaz obligaría a tocar
/// Infrastructure en T2 (fuera de alcance) o rompería la compilación de la solución. Con un
/// puerto propio, T3 lo implementa y registra SIN modificar ficheros existentes.</item>
/// <item>ISP: el único caso de uso que necesita el update condicional es la transición.</item>
/// </list>
/// La implementación (T3) sigue el patrón de 004/006: <c>UPDATE … WHERE Id = @id AND
/// OrganizationId = @org AND Status = @from</c> verificando filas afectadas.
/// </summary>
/// <remarks>
/// <para>
/// <b>Semántica</b>: el agregado llegó leído con <paramref name="expectedFrom"/> y fue mutado por
/// Domain (<c>TransitionTo</c>: estado nuevo + <c>UpdatedAt</c> — ÚNICOS cambios del caso de uso;
/// comentarios y asignación persisten por sus propios caminos). La implementación persiste ese
/// resultado CON LA CONDICIÓN de que la fila persistida SIGA en <paramref name="expectedFrom"/>:
/// <see langword="true"/> (1 fila) ⇒ la transición es la ganadora y quedó aplicada;
/// <see langword="false"/> (0 filas) ⇒ otra petición cambió el estado bajo nosotros (o la fila
/// ya no existe en ese estado): NADA se persiste y el handler responde el MISMO 409
/// <c>Incident.InvalidTransition</c> que la máquina (determinista, sin estado corrupto, US-1).
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: la condición incluye SIEMPRE la organización del
/// agregado; la implementación jamás actualiza filas cross-tenant ni usa
/// <c>IgnoreQueryFilters</c>.
/// </para>
/// <para>
/// <b>Eventos</b>: los eventos de dominio del agregado NO se publican aquí — el handler solo los
/// publica si el guard devuelve <see langword="true"/> (la perdedora no emite
/// <c>IncidentStateChanged</c>: nada ocurrió).
/// </para>
/// </remarks>
public interface IIncidentStatusGuard
{
    /// <summary>
    /// Persiste la transición del agregado solo si la fila sigue en
    /// <paramref name="expectedFrom"/>; <see langword="false"/> = conflicto paralelo (0 filas).
    /// </summary>
    Task<bool> SaveWithStatusGuardAsync(Incident incident, IncidentStatus expectedFrom, CancellationToken cancellationToken = default);
}
