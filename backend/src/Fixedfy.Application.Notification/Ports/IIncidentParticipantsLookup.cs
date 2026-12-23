namespace Fixedfy.Application.Notification.Ports;

/// <summary>
/// Resultado del lookup de participantes de una incidencia (spec 009, D2): los eventos
/// <c>IncidentStateChanged</c>/<c>IncidentCommented</c>/<c>IncidentCreated</c>/
/// <c>IncidentAttachmentAdded</c> NO traen el "creador" en su payload (payload mínimo de
/// 006-008), así que el consumidor lo resuelve con este puerto. Sin PII: Guids opacos +
/// reference (la referencia es el texto <c>INC-NNNNNN</c> del evento, dato público interno).
/// </summary>
/// <param name="CreatorUserId">Guid opaco del actor creador (<c>Incident.CreatedBy</c>).</param>
/// <param name="AssigneeUserId">Guid opaco del asignado actual (<c>Incident.AssignedTo</c>); null si la incidencia no tiene asignado.</param>
/// <param name="Reference">Reference humana de la incidencia (p. ej. <c>INC-000001</c>).</param>
public sealed record IncidentParticipants(Guid CreatorUserId, Guid? AssigneeUserId, string Reference);

/// <summary>
/// Puerto de consulta de participantes de una incidencia de Ticketing (Application.Notification;
/// implementación EF en <b>T2</b>). Delimita el conocimiento de Notification sobre Ticketing a
/// ESTA consulta read-only: el contexto Notification jamás referencia al repositorio ni al
/// agregado de Ticketing (AGENTS §2, contexto a contexto).
/// </summary>
/// <remarks>
/// <para>
/// <b>Contrato EXACTO para T2</b> (implementación EF sobre el contexto compartido):
/// </para>
/// <list type="number">
/// <item>Carga el incidente por <paramref name="incidentId"/> + <paramref name="organizationId"/>
/// (tenant-scoped; filtro global EF como primera barrera, el parámetro como segunda — JAMÁS
/// <c>IgnoreQueryFilters</c>).</item>
/// <item>Inexistente o de otro tenant → <c>null</c> (sin oráculo; el handler SKIPea sin error).
/// Igual si la incidencia fue purgada por retención.</item>
/// <item><see cref="IncidentParticipants.CreatorUserId"/> = <c>Incident.CreatedBy.Value</c>;
/// <see cref="IncidentParticipants.AssigneeUserId"/> = <c>Incident.AssignedTo?.Value</c>
/// (nullable); <see cref="IncidentParticipants.Reference"/> = <c>Incident.Reference.Value</c>.</item>
/// <item>Read-only: NINGÚN efecto sobre el change tracker de escritura (el commit de la
/// notificación es el <c>IUnitOfWork.CommitAsync</c> del handler consumidor).</item>
/// </list>
/// </remarks>
public interface IIncidentParticipantsLookup
{
    Task<IncidentParticipants?> GetCreatorAndAssigneeAsync(
        Guid organizationId,
        Guid incidentId,
        CancellationToken cancellationToken = default);
}
