using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Enriquecimiento de lectura de incidencias por joins EN LOTE (spec 006 D6/D8 y 007; implementa
/// el puerto exacto <see cref="IIncidentReadEnricher"/>): resuelve los nombres VIVOS de la
/// taxonomía 005 (renombrar actualiza las listas; snapshot congelado no — D6) y los emails de
/// USUARIO (007: CREADOR, ASIGNADO y AUTOR de cada comentario cargado de la conversación; 008:
/// UPLOADER de cada adjunto cargado de la raíz — la conversación y los adjuntos llegan en el
/// lote vía <c>Incident.Comments</c>/<c>Incident.Attachments</c> cuando la raíz se leyó con
/// <c>EfIncidentRepository.GetAsync</c>) con la MENOR cantidad de consultas por lote (3
/// consultas acotadas por los ids del lote), sin exponer <c>DbContext</c> a Application
/// (AGENTS §2). Los ids no resueltos dentro del tenant (dato huérfano o cross-tenant —
/// indistinguible) NO aparecen en el diccionario: Application muestra cadena vacía, sin oráculo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: el <paramref name="organizationId"/> acota TODAS las
/// consultas (filtro global de la convención + parámetro explícito; sin
/// <c>IgnoreQueryFilters</c>). Los emails salen del join <c>Memberships</c> (del tenant) ×
/// <c>Users</c>: un usuario sin membership en el tenant NO resuelve email aunque exista en la
/// tabla global de autenticación (D8: dato interno del tenant).
/// </para>
/// <para>
/// <b>Estado de la membership</b>: el join NO exige <c>Status = Active</c> — la atribución de
/// un incidente ya creado es dato histórico del tenant; la anonimización RGPD (004) es quien
/// sustituye el email por placeholder. Sin PII hacia fuera: los resultados solo alimentan los
/// cuerpos de lista/detalle del PROPIO tenant (jamás eventos, auditoría ni logs).
/// </para>
/// <para>
/// Los <c>Contains</c> por lote son consultas parameterizadas de EF (dual-BD; los ids se
/// comparan como Guid — espacio de proveedor — tras la conversión declarada de cada VO).
/// </para>
/// </remarks>
public sealed class EfIncidentReadEnricher(FixedfyDbContext dbContext) : IIncidentReadEnricher
{
    public async Task<IncidentEnrichment> EnrichAsync(
        OrganizationId organizationId,
        IReadOnlyCollection<Incident> incidents,
        CancellationToken cancellationToken = default)
    {
        if (incidents.Count == 0)
        {
            return new IncidentEnrichment(
                new Dictionary<Guid, string>(),
                new Dictionary<Guid, string>(),
                new Dictionary<Guid, string>());
        }

        // Nombres VIVOS de la taxonomía del propio tenant (D6): activos e inactivos (el
        // incidente puede referenciar una entrada desactivada DESPUÉS de su creación).
        // 008: el lote de emails incluye TAMBIÉN el uploader de cada adjunto cargado de la
        // raíz (la semántica de ausencia — huérfano → cadena vacía en Application — no cambia).
        var categoryIds = incidents.Select(incident => incident.CategoryId).Distinct().ToList();
        var categoryNames = await dbContext.Categories
            .Where(category => category.OrganizationId == organizationId && categoryIds.Contains(category.Id))
            .Select(category => new { category.Id, Name = category.Name.Value })
            .ToDictionaryAsync(row => row.Id.Value, row => row.Name, cancellationToken);

        var priorityIds = incidents.Select(incident => incident.PriorityId).Distinct().ToList();
        var priorityNames = await dbContext.Priorities
            .Where(priority => priority.OrganizationId == organizationId && priorityIds.Contains(priority.Id))
            .Select(priority => new { priority.Id, Name = priority.Name.Value })
            .ToDictionaryAsync(row => row.Id.Value, row => row.Name, cancellationToken);

        var userEmails = await ResolveUserEmailsAsync(organizationId, incidents, cancellationToken);

        return new IncidentEnrichment(categoryNames, priorityNames, userEmails);
    }

    /// <summary>
    /// Emails del lote (D8): primero los miembros del tenant (proyección escalar de
    /// <c>Memberships</c>), y después los emails de los ids relevantes (007: CREADOR, ASIGNADO
    /// y AUTOR de cada comentario visible de la conversación — ver doc del puerto) sobre
    /// <c>Users</c>, entidad global de autenticación SIN filtro — el vínculo con el tenant ES
    /// la membership. Dos consultas acotadas, sin contains sobre columnas convertidas ajenas al
    /// espacio Guid (dual-BD, sin sorpresas de traducción).
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> ResolveUserEmailsAsync(
        OrganizationId organizationId,
        IReadOnlyCollection<Incident> incidents,
        CancellationToken cancellationToken)
    {
        var actorGuids = new HashSet<Guid>();

        foreach (var incident in incidents)
        {
            actorGuids.Add(incident.CreatedBy.Value);

            // Asignado (007 US-2/US-4): lista y detalle exponen assigned-to-email.
            if (incident.AssignedTo is { } assignedTo)
            {
                actorGuids.Add(assignedTo.Value);
            }

            // Autores de la conversación (007 US-3/US-4): la colección de la raíz llega cargada
            // en el detalle (GetAsync); en la lista no hay comentarios cargados (lote vacío).
            foreach (var comment in incident.Comments)
            {
                actorGuids.Add(comment.AuthorId.Value);
            }

            // Uploaders de los adjuntos (008 US-3): la colección de la raíz llega cargada en el
            // detalle (GetAsync); el email alimenta attachment-item uploaded-by-email.
            foreach (var attachment in incident.Attachments)
            {
                actorGuids.Add(attachment.UploadedBy.Value);
            }
        }

        if (actorGuids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        Guid organization = organizationId;

        var memberUserIds = await dbContext.Memberships
            .Where(membership => (Guid)membership.OrganizationId == organization)
            .Select(membership => membership.UserId.Value)
            .ToListAsync(cancellationToken);

        var targetUserIds = memberUserIds
            .Where(actorGuids.Contains)
            .Distinct()
            .ToList();

        return await ResolveEmailsOfUsersAsync(targetUserIds, cancellationToken);
    }

    private async Task<IReadOnlyDictionary<Guid, string>> ResolveEmailsOfUsersAsync(
        List<Guid> userIds,
        CancellationToken cancellationToken)
    {
        var emails = await dbContext.Users
            .Where(user => userIds.Contains(user.Id))
            .Select(user => new { Id = user.Id.Value, Email = user.Email.Value })
            .ToListAsync(cancellationToken);

        return emails.ToDictionary(row => row.Id, row => row.Email);
    }
}
