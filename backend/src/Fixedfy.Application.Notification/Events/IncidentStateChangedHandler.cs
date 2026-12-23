using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Persistence;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Notification;
using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using MediatR;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;
using NotificationOrganizationId = Fixedfy.Domain.Notification.ValueObjects.OrganizationId;

namespace Fixedfy.Application.Notification.Events;

/// <summary>
/// Consumidor de <see cref="IncidentStateChanged"/> (spec 009, US-2/D2). <b>Un SOLO handler
/// discrimina por destino (decisión documentada)</b>: solo las transiciones a
/// <c>Resolved</c> (y a un futuro <c>Rejected</c>, inalcanzable hoy — la máquina D5 de 007 no
/// tiene ese estado) generan notificación; las demás aristas (Open→InProgress, Resolved→Open,
/// Resolved→Closed) NO están en la política D2 y se ignoran silenciosamente (sin commit).
/// </summary>
/// <remarks>
/// El "creador" NO viaja en el payload (006-008, payload mínimo): se resuelve con
/// <see cref="IIncidentParticipantsLookup"/> (T2 EF; contrato en el puerto). Destinatarios =
/// {creador, asignado actual} deduplicados, excluido el actor causal (D2). El lookup sin
/// resultado (incidencia purgada/ajena — no debería ocurrir post-commit) SKIPea sin fallar:
/// la entrega del aviso es best-effort y jamás rompe el flujo del evento original.
/// </remarks>
public sealed class IncidentStateChangedHandler(
    INotificationRepository repository,
    IIncidentParticipantsLookup participantsLookup,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock) : INotificationHandler<IncidentStateChanged>
{
    public async Task Handle(IncidentStateChanged notification, CancellationToken cancellationToken)
    {
        // Discriminación por destino (US-2): Resolved hoy; Rejected reservado (rama muerta
        // defensiva — si 012+ añade el estado, la D2 ya está cableada). La FÁBRICA fija el tipo
        // de la notificación (Domain), el handler solo elige cuál invocar.
        var toValue = notification.To.Value;
        var isRejected = toValue == "Rejected"; // inalcanzable hoy (D5 de 007)

        if (toValue != IncidentStatus.ResolvedValue && !isRejected)
        {
            return; // arista fuera de la política D2: sin notificación (decisión documentada)
        }

        var participants = await participantsLookup.GetCreatorAndAssigneeAsync(
            notification.OrganizationId.Value, notification.IncidentId.Value, cancellationToken);

        if (participants is null)
        {
            return; // incidente no resoluble (purga/aislamiento): best-effort, skip
        }

        var recipients = RecipientPolicy.ForParticipants(
            notification.ActorId, participants.CreatorUserId, participants.AssigneeUserId);

        if (recipients.Count == 0)
        {
            return; // todos los candidatos son el propio actor: nada que notificar
        }

        var organizationId = NotificationOrganizationId.From(notification.OrganizationId);
        var incidentId = notification.IncidentId.Value;

        foreach (var recipient in recipients)
        {
            await repository.AddAsync(isRejected
                ? NotificationAggregate.ForIncidentStateRejectedInApp(
                    NotificationId.Create(), organizationId, UserId.From(recipient), incidentId,
                    notification.OccurredAt, clock)
                : NotificationAggregate.ForIncidentStateResolvedInApp(
                    NotificationId.Create(), organizationId, UserId.From(recipient), incidentId,
                    notification.OccurredAt, clock), cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
    }
}
