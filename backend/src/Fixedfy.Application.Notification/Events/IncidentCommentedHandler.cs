using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Persistence;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Notification;
using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Domain.Ticketing.Events;
using MediatR;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;
using NotificationOrganizationId = Fixedfy.Domain.Notification.ValueObjects.OrganizationId;

namespace Fixedfy.Application.Notification.Events;

/// <summary>
/// Consumidor de <see cref="IncidentCommented"/> (spec 009, US-2/D2): creador + asignado
/// (deduplicados), excluido el AUTOR del comentario. El cuerpo del comentario NO viaja (el
/// evento no lo lleva) y la notificación jamás lo almacenará (sin PII, spec §6).
/// </summary>
/// <remarks>
/// <b>Decisión documentada</b>: la marca <c>IsInternal</c> del evento NO cambia el
/// destinatario en v1 — D2 es literal ("creador + asignado, excluido el autor") y la
/// notificación no expone contenido (solo que hay actividad en la incidencia); el refinamiento
/// por marca queda registrado como posible mejora (spec §1: fuera de alcance las preferencias
/// granulares). El "creador" llega por <see cref="IIncidentParticipantsLookup"/> (payload mínimo
/// de 007); el lookup sin resultado SKIPea sin fallar (best-effort).
/// </remarks>
public sealed class IncidentCommentedHandler(
    INotificationRepository repository,
    IIncidentParticipantsLookup participantsLookup,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock) : INotificationHandler<IncidentCommented>
{
    public async Task Handle(IncidentCommented notification, CancellationToken cancellationToken)
    {
        var participants = await participantsLookup.GetCreatorAndAssigneeAsync(
            notification.OrganizationId.Value, notification.IncidentId.Value, cancellationToken);

        if (participants is null)
        {
            return; // incidente no resoluble (purga/aislamiento): best-effort, skip
        }

        var recipients = RecipientPolicy.ForParticipants(
            notification.AuthorId, participants.CreatorUserId, participants.AssigneeUserId);

        if (recipients.Count == 0)
        {
            return; // autor == creador == asignado (único candidato): nada que notificar
        }

        var organizationId = NotificationOrganizationId.From(notification.OrganizationId);
        var incidentId = notification.IncidentId.Value;

        foreach (var recipient in recipients)
        {
            await repository.AddAsync(NotificationAggregate.ForIncidentCommentedInApp(
                NotificationId.Create(), organizationId, UserId.From(recipient), incidentId,
                notification.OccurredAt, clock), cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
    }
}
