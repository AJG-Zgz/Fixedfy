using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Notification.ValueObjects;

namespace Fixedfy.Domain.Notification;

/// <summary>
/// Raíz del agregado <c>Notification</c> (spec 009, §5). CONSUMIDOR terminal de los eventos de
/// Ticketing: no emite eventos de dominio (v1). Cada fila es un aviso (tipo) hacia UN
/// destinatario por UN canal, con su propio ciclo de vida de entrega.
/// </summary>
/// <remarks>
/// <para>
/// <b>Modelo de entrega in-app vs email (decisión ratificada en la tarea T1)</b>: la entrega
/// in-app es LOCAL (la fila se escribe y ya está "en el feed"), así que el in-app NACE
/// <see cref="NotificationStatus.Sent"/> con <see cref="SentAt"/> — <see cref="NotificationStatus.Pending"/>
/// queda reservado al email, que sí es best-effort post-commit y lo entrega el procesador de T2
/// (<c>MarkSent</c>/<c>MarkFailed</c>). La máquina de estados rige ambas: si el in-app fallara
/// al escribirse (commit), la fila simplemente no existe (no hay fila Failed in-app en v1) y el
/// email fallido transita Pending → Failed → Dead (3 fallos, US-3/DLQ).
/// </para>
/// <para>
/// <b>Tipos y fábricas</b>: una fábrica estática <c>For…</c> por (evento × canal) fija el
/// (Type, Channel, Status inicial) de forma INMUTABLE — Application no puede construir una
/// combinación inválida. <c>PayloadRef</c> (reference del incidente) SOLO viaja en
/// <see cref="NotificationType.IncidentCreated"/> (el evento la lleva); los demás eventos no
/// la llevan (decisión spec §5: payload mínimo) — si la entrega de email (T2) necesita la
/// reference, la resuelve por el lookup de participantes, no por el agregado. El
/// <see cref="IncidentId"/> es Guid opaco del contexto Ticketing (sin VO cruzado, misma
/// decisión de desacoplamiento de 005/006).
/// </para>
/// <para>
/// <b>Sin PII (spec §6)</b>: el agregado jamás almacena email, nombres ni contenido (cuerpo de
/// comentario, nombre de fichero) — solo Guids opacos + reference + códigos de error técnicos
/// sin datos del usuario.
/// </para>
/// </remarks>
public sealed class Notification : AggregateRoot<NotificationId>
{
    /// <summary>Número de fallos de entrega que agota la cola → <see cref="NotificationStatus.Dead"/> (US-3).</summary>
    public const int MaxAttempts = 3;

    public OrganizationId OrganizationId { get; private set; } = null!;

    /// <summary>Destinatario (Guid opaco; el email real se resuelve por join en T2 — sin PII).</summary>
    public UserId RecipientUserId { get; private set; } = null!;

    public NotificationType Type { get; private set; }

    public NotificationChannel Channel { get; private set; }

    public NotificationStatus Status { get; private set; }

    /// <summary>Intentos de entrega CONSUMIDOS (email). El in-app nace entregado: siempre 0.</summary>
    public int Attempts { get; private set; }

    /// <summary>Código técnico del último fallo de entrega (sin PII — códigos de Application, jamás mensajes con datos del usuario).</summary>
    public string? LastErrorCode { get; private set; }

    /// <summary>Guid opaco de la incidencia origen (contexto Ticketing); null = aviso sin incidente (no existe en v1).</summary>
    public Guid? IncidentId { get; private set; }

    /// <summary>Reference del incidente cuando el evento la lleva (solo IncidentCreated); null en el resto.</summary>
    public string? PayloadRef { get; private set; }

    /// <summary>Instante del evento de dominio que originó el aviso (determinista con el reloj del test).</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Instante de entrega (in-app: la escritura; email: el envío SMTP exitoso).</summary>
    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>Marca de lectura (overlay in-app; el email no participa del feed en v1).</summary>
    public DateTimeOffset? ReadAt { get; private set; }

    private Notification() { } // EF Core

    private Notification(
        NotificationId id,
        OrganizationId organizationId,
        UserId recipientUserId,
        NotificationType type,
        NotificationChannel channel,
        NotificationStatus initialStatus,
        Guid? incidentId,
        string? payloadRef,
        DateTimeOffset occurredAt,
        IDateTimeProvider clock)
        : base(id)
    {
        if (organizationId.Value == Guid.Empty)
        {
            throw new ArgumentException("The organization id cannot be empty", nameof(organizationId));
        }

        if (recipientUserId.Value == Guid.Empty)
        {
            throw new ArgumentException("The recipient user id cannot be empty", nameof(recipientUserId));
        }

        OrganizationId = organizationId;
        RecipientUserId = recipientUserId;
        Type = type;
        Channel = channel;
        Status = initialStatus;
        IncidentId = incidentId == Guid.Empty ? null : incidentId;
        PayloadRef = string.IsNullOrWhiteSpace(payloadRef) ? null : payloadRef;
        OccurredAt = occurredAt;
        SentAt = initialStatus == NotificationStatus.Sent ? clock.UtcNow : null;
    }

    // ------------------------------------------------------------------
    // Fábricas por (evento × canal) — decisión D2 materializada en Domain.
    // ------------------------------------------------------------------

    /// <summary>
    /// Aviso in-app de creación (D2): nace <see cref="NotificationStatus.Sent"/> (entrega local).
    /// Lleva <paramref name="payloadRef"/> (reference) porque <c>IncidentCreated</c> la trae.
    /// </summary>
    public static Notification ForIncidentCreated(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, string reference, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentCreated,
            NotificationChannel.InApp, NotificationStatus.Sent, incidentId, reference, occurredAt, clock);

    /// <summary>El IN-APP de la asignación (D2/US-1): nace <see cref="NotificationStatus.Sent"/>.</summary>
    public static Notification ForIncidentAssignedInApp(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentAssigned,
            NotificationChannel.InApp, NotificationStatus.Sent, incidentId, null, occurredAt, clock);

    /// <summary>
    /// El EMAIL de la asignación (D2/US-3): nace <see cref="NotificationStatus.Pending"/> — el
    /// procesador de entrega de T2 lo consume (<c>ListPendingEmailAsync</c>) y transita la
    /// máquina (MarkSent/MarkFailed×3 → Dead). Sin PII: la dirección la resuelve T2 por join.
    /// </summary>
    public static Notification ForIncidentAssignedEmail(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentAssigned,
            NotificationChannel.Email, NotificationStatus.Pending, incidentId, null, occurredAt, clock);

    /// <summary>Aviso in-app de transición a Resolved (D2/US-2): nace <see cref="NotificationStatus.Sent"/>.</summary>
    public static Notification ForIncidentStateResolvedInApp(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentStateResolved,
            NotificationChannel.InApp, NotificationStatus.Sent, incidentId, null, occurredAt, clock);

    /// <summary>
    /// Aviso in-app de transición a Rejected (D2/US-2). INALCANZABLE hoy (la máquina D5 de 007
    /// no tiene estado Rejected): fábrica reservada por la spec — el handler nunca la invoca.
    /// </summary>
    public static Notification ForIncidentStateRejectedInApp(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentStateRejected,
            NotificationChannel.InApp, NotificationStatus.Sent, incidentId, null, occurredAt, clock);

    /// <summary>
    /// Aviso in-app de comentario (D2/US-2): nace <see cref="NotificationStatus.Sent"/>. Sin
    /// cuerpo del comentario ni payloadRef (el evento no los lleva — sin PII).
    /// </summary>
    public static Notification ForIncidentCommentedInApp(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentCommented,
            NotificationChannel.InApp, NotificationStatus.Sent, incidentId, null, occurredAt, clock);

    /// <summary>
    /// Aviso in-app de adjunto añadido (D2): nace <see cref="NotificationStatus.Sent"/>. Sin
    /// nombre de fichero (el evento no lo lleva — sin PII) ni payloadRef.
    /// </summary>
    public static Notification ForIncidentAttachmentAddedInApp(
        NotificationId id, OrganizationId organizationId, UserId recipientUserId,
        Guid incidentId, DateTimeOffset occurredAt, IDateTimeProvider clock) =>
        Create(id, organizationId, recipientUserId, NotificationType.IncidentAttachmentAdded,
            NotificationChannel.InApp, NotificationStatus.Sent, incidentId, null, occurredAt, clock);

    private static Notification Create(
        NotificationId id,
        OrganizationId organizationId,
        UserId recipientUserId,
        NotificationType type,
        NotificationChannel channel,
        NotificationStatus initialStatus,
        Guid? incidentId,
        string? payloadRef,
        DateTimeOffset occurredAt,
        IDateTimeProvider clock) =>
        new(id, organizationId, recipientUserId, type, channel, initialStatus, incidentId, payloadRef, occurredAt, clock);

    // ------------------------------------------------------------------
    // Máquina de estados de entrega (reglas en Domain, spec §5).
    // ------------------------------------------------------------------

    /// <summary>La notificación aún no fue leída (overlay in-app).</summary>
    public bool IsUnread => ReadAt is null;

    /// <summary>
    /// Marca la entrega como completada: Pending → Sent (email enviado) o Failed → Sent
    /// (reintento exitoso; <see cref="Attempts"/> se CONSERVA como histórico). Invalido desde
    /// Sent (ya entregada) y Dead (terminal) → <c>Notification.InvalidTransition</c>.
    /// </summary>
    public Result MarkSent(DateTimeOffset at)
    {
        if (Status is NotificationStatus.Sent or NotificationStatus.Dead)
        {
            return Result.Failure(InvalidTransition(
                $"Cannot mark as sent a notification already in status '{Status}'"));
        }

        Status = NotificationStatus.Sent;
        SentAt = at;
        return Result.Success();
    }

    /// <summary>
    /// Registra un fallo de entrega: incrementa <see cref="Attempts"/>, estampa
    /// <paramref name="errorCode"/> (técnico, sin PII) y transita Pending/Failed → Failed, o →
    /// <see cref="NotificationStatus.Dead"/> al AGOTAR los reintentos (tercer fallo:
    /// <see cref="Attempts"/> == <see cref="MaxAttempts"/> — US-3: "con 3 fallos → Dead").
    /// Invalido desde Sent (entregada: nada que reintentar) y Dead (terminal).
    /// </summary>
    public Result MarkFailed(string errorCode, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            return Result.Failure(new Error("Notification.InvalidErrorCode", "A failure code is required"));
        }

        if (Status is NotificationStatus.Sent or NotificationStatus.Dead)
        {
            return Result.Failure(InvalidTransition(
                $"Cannot mark as failed a notification in status '{Status}'"));
        }

        Attempts++;
        LastErrorCode = errorCode.Trim();

        Status = Attempts >= MaxAttempts ? NotificationStatus.Dead : NotificationStatus.Failed;
        return Result.Success();
    }

    /// <summary>
    /// Transición OPERATIVA a DLQ (<see cref="NotificationStatus.Dead"/>) sin agotar reintentos
    /// (purga administrativa). Invalida desde Sent (nada que purgar) y Dead (ya está).
    /// </summary>
    public Result MarkDead()
    {
        if (Status is NotificationStatus.Sent or NotificationStatus.Dead)
        {
            return Result.Failure(InvalidTransition(
                $"Cannot mark as dead a notification in status '{Status}'"));
        }

        Status = NotificationStatus.Dead;
        return Result.Success();
    }

    /// <summary>
    /// Marca de lectura (overlay in-app, spec §4 US-4): <b>IDEMPOTENTE</b> — una segunda llamada
    /// es no-op exitosa (según spec: "ya leída → 204"). Solo válida sobre Sent IN-APP:
    /// Pending/Failed/Dead (entrega no completada) y el canal Email (no participa del feed)
    /// devuelven <c>Notification.InvalidTransition</c> (T3 → 409/422 según código).
    /// </summary>
    public Result MarkRead(DateTimeOffset at)
    {
        if (ReadAt is not null)
        {
            return Result.Success(); // idempotente: ya leída, sin mutación
        }

        if (Channel is not NotificationChannel.InApp)
        {
            return Result.Failure(InvalidTransition("Only in-app notifications can be marked as read"));
        }

        if (Status is not NotificationStatus.Sent)
        {
            return Result.Failure(InvalidTransition(
                $"Cannot mark as read a notification in status '{Status}'"));
        }

        ReadAt = at;
        return Result.Success();
    }

    private static Error InvalidTransition(string description) =>
        new("Notification.InvalidTransition", description);
}
