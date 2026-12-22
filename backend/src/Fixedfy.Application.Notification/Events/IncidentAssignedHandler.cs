using Fixedfy.Application.Messaging;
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
/// Consumidor de <see cref="IncidentAssigned"/> (spec 009, US-1/D2): crea para el asignado
/// (excluido el actor causal — self-assignment no se notifica) DOS filas independientes:
/// la IN-APP nace <see cref="NotificationStatus.Sent"/> (entrega local, visible en el feed al
/// instante) y la EMAIL nace <see cref="NotificationStatus.Pending"/> para el procesador de
/// entrega de T2 (best-effort post-commit: un fallo de SMTP jamás afecta la respuesta HTTP
/// original, US-3/plan §8). El commit único va por <see cref="IUnitOfWork.CommitAsync"/>
/// (patrón 016). <b>Granularidad de handlers (decisión documentada)</b>: un handler MediatR por
/// evento — cada D2 es distinta y ninguna comparte estado; el tipo de notificación vive fijado
/// por la fábrica de Domain.
/// </summary>
/// <remarks>
/// Los Guids del evento son opacos (006-008, sin PII): el evento YA trae al asignado, así que
/// este handler NO necesita el lookup de participantes. Registro DI: MediatR lo escanea desde
/// el ensamblado en el composition root de Api (MessagingSetup, T3) — el patrón del repo no usa
/// extensión <c>Add…Application</c>.
/// </remarks>
public sealed class IncidentAssignedHandler(
    INotificationRepository repository,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock) : INotificationHandler<IncidentAssigned>
{
    public async Task Handle(IncidentAssigned notification, CancellationToken cancellationToken)
    {
        var recipients = RecipientPolicy.ForAssigned(notification.ActorId, notification.AssigneeId);
        if (recipients.Count == 0)
        {
            return; // self-assignment (o evento degenerado): nada que notificar ni que commitear
        }

        var organizationId = NotificationOrganizationId.From(notification.OrganizationId);
        var incidentId = notification.IncidentId.Value;

        foreach (var recipient in recipients)
        {
            var recipientUserId = UserId.From(recipient);

            // In-app: nace ENTREGADA (SentAt = reloj del handler, entrega local — decisión T1).
            await repository.AddAsync(NotificationAggregate.ForIncidentAssignedInApp(
                NotificationId.Create(), organizationId, recipientUserId, incidentId,
                notification.OccurredAt, clock), cancellationToken);

            // Email: nace PENDIENTE; la entrega (SMTP, plantillas es/en, reintentos×3 → Dead)
            // la materializa T2 resolviendo la dirección por join (sin PII en la fila).
            await repository.AddAsync(NotificationAggregate.ForIncidentAssignedEmail(
                NotificationId.Create(), organizationId, recipientUserId, incidentId,
                notification.OccurredAt, clock), cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
    }
}
