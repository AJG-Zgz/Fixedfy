using Fixedfy.Application.Notification.Ports;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lookup EF de participantes de una incidencia para los consumidores de eventos de Notification
/// (spec 009, D2; implementa el puerto exacto <see cref="IIncidentParticipantsLookup"/>). Delimita
/// el conocimiento de Notification sobre Ticketing a ESTA consulta read-only.
/// </summary>
/// <remarks>
/// <para>
/// <b>Contrato del puerto aplicado al pie de la letra</b>: carga el incidente por
/// <paramref name="incidentId"/> + <paramref name="organizationId"/> con el filtro global de la
/// convención como primera barrera y el parámetro como segunda — JAMÁS
/// <c>IgnoreQueryFilters</c>. Inexistente o de OTRO tenant → <see langword="null"/> (sin
/// oráculo; el handler SKIPea sin error, igual si la retención la purgó).
/// </para>
/// <para>
/// <b>Read-only</b>: la entidad se materializa con <c>AsNoTracking</c> — NINGÚN efecto sobre el
/// change tracker de escritura (el commit de la notificación es el <c>IUnitOfWork.CommitAsync</c>
/// del handler consumidor).
/// </para>
/// <para>
/// <b>Hidratación de VOs</b>: la entidad se carga completa (patrón probado de los repos de
/// Ticketing) y los Guids se leen EN MEMORIA desde los value objects
/// (<c>Incident.CreatedBy.Value</c>, <c>Incident.AssignedTo?.Value</c>,
/// <c>Incident.Reference.Value</c>) — evita traducir proyecciones sobre VOs nullable en dual-BD.
/// </para>
/// </remarks>
public sealed class EfIncidentParticipantsLookup(FixedfyDbContext dbContext) : IIncidentParticipantsLookup
{
    public async Task<IncidentParticipants?> GetCreatorAndAssigneeAsync(
        Guid organizationId,
        Guid incidentId,
        CancellationToken cancellationToken = default)
    {
        var incident = await dbContext.Incidents
            .AsNoTracking()
            .FirstOrDefaultAsync(
                candidate => candidate.Id == IncidentId.From(incidentId)
                    && candidate.OrganizationId == TicketingOrganizationId.From(organizationId),
                cancellationToken);

        if (incident is null)
        {
            return null; // otro tenant / inexistente / purgada por retención: uniforme, sin oráculo
        }

        return new IncidentParticipants(
            incident.CreatedBy.Value,
            incident.AssignedTo?.Value,
            incident.Reference.Value);
    }
}
