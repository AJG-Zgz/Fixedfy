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
/// Consumidor de <see cref="IncidentCreated"/> (spec 009, D2): avisa SOLO al asignado si ya
/// existe en el momento de la creación; sin asignado → SKIP (sin fila, sin commit — decisión
/// documentada: no hay "buzón de la organización" en v1, fuera de alcance según spec §1). El
/// actor causal (el propio creador) queda excluido por construcción cuando es él mismo el
/// asignado (self-assignment no notifica).
/// </summary>
/// <remarks>
/// Este evento es el ÚNICO que trae la <see cref="Fixedfy.Domain.Ticketing.ValueObjects.Reference"/>
/// → la fila in-app la lleva en <c>PayloadRef</c> (payload mínimo, spec §5). El "asignado" llega
/// por <see cref="IIncidentParticipantsLookup"/> (el evento no lo trae); el lookup sin resultado
/// SKIPea sin fallar (best-effort).
/// </remarks>
public sealed class IncidentCreatedHandler(
    INotificationRepository repository,
    IIncidentParticipantsLookup participantsLookup,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock) : INotificationHandler<IncidentCreated>
{
    public async Task Handle(IncidentCreated notification, CancellationToken cancellationToken)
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
            return; // sin asignado (o asignado == creador): D2 → skip, sin commit
        }

        // Único evento con reference en el payload: se estampa en PayloadRef.
        await repository.AddAsync(NotificationAggregate.ForIncidentCreated(
            NotificationId.Create(), NotificationOrganizationId.From(notification.OrganizationId),
            UserId.From(recipients[0]), notification.IncidentId.Value,
            participants.Reference, notification.OccurredAt, clock), cancellationToken);

        await unitOfWork.CommitAsync(cancellationToken);
    }
}
