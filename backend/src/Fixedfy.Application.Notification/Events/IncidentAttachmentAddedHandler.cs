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
/// Consumidor de <see cref="IncidentAttachmentAdded"/> (spec 009, D2): avisa SOLO al asignado
/// si existe; sin asignado → SKIP (sin fila, sin commit). Sin nombre de fichero ni content-type:
/// el evento no los lleva (008, sin PII) y la notificación jamás los almacenará.
/// </summary>
/// <remarks>
/// El "asignado" llega por <see cref="IIncidentParticipantsLookup"/> (payload mínimo de 008);
/// el lookup sin resultado SKIPea sin fallar (best-effort).
/// </remarks>
public sealed class IncidentAttachmentAddedHandler(
    INotificationRepository repository,
    IIncidentParticipantsLookup participantsLookup,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock) : INotificationHandler<IncidentAttachmentAdded>
{
    public async Task Handle(IncidentAttachmentAdded notification, CancellationToken cancellationToken)
    {
        var participants = await participantsLookup.GetCreatorAndAssigneeAsync(
            notification.OrganizationId.Value, notification.IncidentId.Value, cancellationToken);

        if (participants is null)
        {
            return; // incidente no resoluble (purga/aislamiento): best-effort, skip
        }

        var recipients = RecipientPolicy.ForAssigneeOnly(notification.ActorId, participants.AssigneeUserId);
        if (recipients.Count == 0)
        {
            return; // sin asignado (o asignado == uploader): D2 → skip, sin commit
        }

        await repository.AddAsync(NotificationAggregate.ForIncidentAttachmentAddedInApp(
            NotificationId.Create(), NotificationOrganizationId.From(notification.OrganizationId),
            UserId.From(recipients[0]), notification.IncidentId.Value,
            notification.OccurredAt, clock), cancellationToken);

        await unitOfWork.CommitAsync(cancellationToken);
    }
}
