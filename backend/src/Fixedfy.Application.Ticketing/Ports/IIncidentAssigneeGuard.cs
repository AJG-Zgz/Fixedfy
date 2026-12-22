using Fixedfy.Domain.Ticketing;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Persistencia CON guardia de asignación del agregado <see cref="Incident"/> (spec 017,
/// BE-INTEG-01: conflicto de asignaciones paralelas). REPLICA el patrón probado del
/// <see cref="IIncidentStatusGuard"/> (007 US-1): puerto NUEVO y SEPARADO — deliberadamente NO
/// añadido a <see cref="IIncidentRepository"/> por la MISMA razón que aquel (contrato EXACTO del
/// repositorio intacto + ISP: el único caso de uso que necesita el update condicional es assign).
/// La implementación persiste la asignación como UNA sentencia condicional:
/// <c>UPDATE Incidents SET AssignedTo/AssignedAt/UpdatedAt WHERE Id = @id AND OrganizationId =
/// @org AND AssignedTo IS NULL</c>, verificando filas afectadas — la carrera la arbitra la BASE
/// DE DATOS (ya no solo Domain + petición única, decisión MVP de 007 que esta spec corrige).
/// </summary>
/// <remarks>
/// <para>
/// <b>Semántica</b>: el agregado llegó SIN asignado y fue mutado por Domain (<c>Assign</c>:
/// <c>AssignedTo</c> + <c>AssignedAt</c> + <c>UpdatedAt</c> — ÚNICOS cambios del caso de uso).
/// <see langword="true"/> (1 fila) ⇒ la asignación es la ganadora y quedó aplicada;
/// <see langword="false"/> (0 filas) ⇒ otra petición asignó el incidente bajo nosotros (o la fila
/// ya no existe / es de otro tenant): NADA se persiste y el handler responde el MISMO 409
/// <c>Incident.AlreadyAssigned</c> que el invariante de Domain (D7 — determinista, sin estado
/// corrupto, sin oráculo).
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: la condición incluye SIEMPRE la organización del
/// agregado Y el filtro global de la convención sigue aplicándose (sin
/// <c>IgnoreQueryFilters</c>). Con un contexto SIN tenant resuelto el UPDATE pliega a cero
/// filas → <see langword="false"/> (fail-closed: jamás se asigna cross-tenant).
/// </para>
/// <para>
/// <b>Eventos</b>: los eventos de dominio del agregado NO se publican aquí — el handler solo
/// publica si el guard devuelve <see langword="true"/> (la perdedora de la carrera no emite
/// <c>IncidentAssigned</c>: nada ocurrió).
/// </para>
/// </remarks>
public interface IIncidentAssigneeGuard
{
    /// <summary>
    /// Persiste la asignación del agregado solo si la fila SIGUE sin asignar
    /// (<c>AssignedTo IS NULL</c>); <see langword="false"/> = conflicto paralelo (0 filas).
    /// </summary>
    Task<bool> SaveWithAssigneeGuardAsync(Incident incident, CancellationToken cancellationToken = default);
}
