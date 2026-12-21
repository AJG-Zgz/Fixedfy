using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Puerto de ENRIQUECIMIENTO de lectura de incidencias (spec 006 D6/D8, plan §8): resuelve los
/// datos que la entidad no contiene y que la API debe exponer — <c>category-name</c> y
/// <c>priority-name</c> (nombres VIVOS de la taxonomía 005, join en lectura; renombrar una
/// entrada actualiza las listas) y <c>created-by-email</c> (join con <c>Users</c>, dato interno
/// del tenant, D8). La implementación vive en Infrastructure (T3) y resuelve el LOTE con la
/// menor cantidad de consultas posible (joins), sin exponer <c>DbContext</c> a Application
/// (AGENTS §2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Decisión de diseño (ratificada para T3/T4)</b>: los handlers de Application devuelven las
/// entidades (o las componen en los read-models de Queries) y el enriquecimiento entra por ESTE
/// puerto único de lote, en lugar de un puerto de "proyección completa" que devolviera los
/// read-models ya montados. Es el diseño MÍNIMO: una sola operación, un solo objeto resultado,
/// y Application conserva el orden/mapeo de presentación (dual-BD, sin collations del motor).
/// El puerto NO pagina: recibe la página YA leída de <see cref="IIncidentRepository"/> para el
/// orden del handler; la resolución de nombres/email es la misma para página o detalle.
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §3/§15)</b>: el <paramref name="organizationId"/> acota
/// TODOS los joins (taxonomía y usuarios del MISMO tenant; filtro global EF + parámetro). Un id
/// que no se resuelva dentro del tenant (dato huérfano) simplemente NO aparece en el
/// diccionario: Application muestra cadena vacía para ese campo (nunca un nombre cross-tenant).
/// </para>
/// <para>
/// <b>007 (contrato extendido para T3)</b>: además del email del creador, el lote debe resolver
/// los emails del ASIGNADO (<see cref="Incident.AssignedTo"/> — lista y detalle, US-2/US-4) y del
/// AUTOR de cada comentario visible del detalle (US-3/US-4), ampliando el conjunto de ids de
/// usuario del join; la semántica de ausencia (huérfano → cadena vacía) no cambia.
/// </para>
/// <summary>
/// <b>008 (contrato extendido para T3)</b>: además de los emails ya resueltos (creador, asignado,
/// autores de comentarios), el lote debe resolver el email del UPLOADER de cada adjunto
/// (<see cref="Incident.Attachments"/> → <see cref="Fixedfy.Domain.Ticketing.Attachment.UploadedBy"/>),
/// que la proyección <see cref="Queries.AttachmentItem"/> del detalle (US-3) expone como
/// <c>uploaded-by-email</c>; la semántica de ausencia (huérfano → cadena vacía) no cambia.
/// </summary>
/// <para>
/// <b>PII</b>: los emails de usuario son datos internos del tenant (D8) — este puerto solo los
/// consume para el cuerpo de lista/detalle del propio tenant; jamás viajan a eventos, auditoría
/// ni logs (los diffs usan ids).
/// </para>
/// </remarks>
public interface IIncidentReadEnricher
{
    /// <summary>
    /// Resuelve, para el lote de incidentes indicado (página o detalle único), los nombres de
    /// categoría/prioridad (por <see cref="CategoryId.Value"/>/<see cref="PriorityId.Value"/>)
    /// y los emails de creador (por <see cref="ActorId.Value"/>) DENTRO del tenant.
    /// </summary>
    /// <param name="organizationId">Organización que acota todos los joins.</param>
    /// <param name="incidents">Incidentes a enriquecer (1..N; puede estar vacío).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>
    /// Diccionarios parciales: la ausencia de una clave significa "no resuelto dentro del
    /// tenant" (dato huérfano o cross-tenant — indistinguible, sin oráculo).
    /// </returns>
    Task<IncidentEnrichment> EnrichAsync(
        OrganizationId organizationId,
        IReadOnlyCollection<Incident> incidents,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resultado del enriquecimiento: diccionarios por id de VO. Las claves ausentes se
/// interpretan como "no resuelto" (Application muestra cadena vacía en ese campo).
/// </summary>
public sealed record IncidentEnrichment(
    IReadOnlyDictionary<Guid, string> CategoryNames,
    IReadOnlyDictionary<Guid, string> PriorityNames,
    IReadOnlyDictionary<Guid, string> UserEmails);
