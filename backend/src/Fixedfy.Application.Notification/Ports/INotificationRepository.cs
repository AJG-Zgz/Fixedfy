using Fixedfy.Domain.Notification;

namespace Fixedfy.Application.Notification.Ports;

/// <summary>
/// Repositorio del agregado <see cref="Notification"/> (raíz del contexto Notification, spec
/// 009). Patrón de <see cref="Fixedfy.Application.Ticketing.Ports.IIncidentRepository"/>: ninguna
/// implementación expone <c>DbContext</c> a Application (AGENTS §2) y la implementación EF vive
/// en Infrastructure (<b>T2</b>: tabla <c>Notifications</c> + filtro global por
/// <c>OrganizationId</c> + índices del plan §4).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant + ownership (AGENTS §3/§15, spec US-4/US-5)</b>: todos los métodos
/// de lectura exigen <paramref name="organizationId"/> Y <paramref name="recipientUserId"/>
/// (ownership <c>RecipientUserId == usuario del JWT</c>) — una notificación de otro tenant o de
/// otro usuario es indistinguible de una inexistente (null / 0 / no aparece). Sin oráculo
/// cross-tenant ni cross-user.
/// </para>
/// <para>
/// <b>Boundary transaccional (patrón 016)</b>: <see cref="AddAsync"/> SOLO pone en cola (change
/// tracker); NO existe <c>SaveChangesAsync</c> en este puerto — el commit único del caso de uso
/// va por <see cref="Fixedfy.Application.Persistence.IUnitOfWork.CommitAsync"/> (igual que los
/// demás contextos migrados a 016). La implementación de T2 comparte el contexto scoped.
/// </para>
/// <para>
/// <b>Sin promesa de orden</b> en las listas: el ORDEN de presentación lo fija Application
/// (<c>OccurredAt</c> DESC, determinista e independiente de collations del motor — dual-BD).
/// </para>
/// </remarks>
public interface INotificationRepository
{
    /// <summary>Pone en cola la creación (el commit va por <see cref="Fixedfy.Application.Persistence.IUnitOfWork.CommitAsync"/>).</summary>
    Task AddAsync(Fixedfy.Domain.Notification.Notification notification, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lookup por id DENTRO de la organización Y del destinatario (null si no existe, es de otro
    /// tenant o es AJENA — 404 uniforme, US-4).
    /// </summary>
    Task<Fixedfy.Domain.Notification.Notification?> GetAsync(
        Fixedfy.Domain.Notification.ValueObjects.NotificationId id,
        Fixedfy.Domain.Notification.ValueObjects.OrganizationId organizationId,
        Guid recipientUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Página del feed IN-APP del destinatario (US-4). <paramref name="page"/>/<paramref name="pageSize"/>
    /// llegan YA validados (1..N, pageSize ≤100 — validador FluentValidation). Con
    /// <paramref name="unreadOnly"/> filtra <c>ReadAt IS NULL</c> (badge/feed). <b>Decisión
    /// documentada</b>: el feed opera SIEMPRE sobre <c>Channel=InApp</c> (el canal in-app ES el
    /// feed; las filas de email —Pending/Failed/Dead— viven fuera y las consume T2 vía
    /// <see cref="ListPendingEmailAsync"/>); el campo <c>channel</c> del contrato queda por
    /// compatibilidad de representación.
    /// </summary>
    Task<IReadOnlyList<Fixedfy.Domain.Notification.Notification>> ListPagedAsync(
        Fixedfy.Domain.Notification.ValueObjects.OrganizationId organizationId,
        Guid recipientUserId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>Total del feed IN-APP del destinatario (base del <c>X-Total-Count</c>; respeta el MISMO filtro unread de la página).</summary>
    Task<int> CountAsync(
        Fixedfy.Domain.Notification.ValueObjects.OrganizationId organizationId,
        Guid recipientUserId,
        bool unreadOnly,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cola de entrega de EMAIL (T2, US-3): notificaciones <c>Channel=Email</c> con estado
    /// <c>Pending</c> o <c>Failed</c> (los reintentos exigen reprocesar las fallidas; Sent/Dead
    /// excluidas — el techo de 3 fallos → Dead lo aplica el agregado).
    /// <b>Sin filtro de tenant a propósito (ruta H1 única documentada en el contexto
    /// Notification — ver <c>PendingEmailDeliveryQueue</c>)</b>: la consume el job de entrega del
    /// SISTEMA (actor
    /// técnico, no petición de usuario), que procesa todos los tenants; el payload de la fila es
    /// sin PII (Guids + reference). T2 resuelve la dirección del destinatario por JOIN
    /// (<c>RecipientUserId → User.Email</c>) y transita la máquina con
    /// <c>MarkSent</c>/<c>MarkFailed</c> (3 fallos → Dead). Escrituras bajo el
    /// <c>TenantWriteInterceptor</c> como el resto (T2 decide el contexto del job).
    /// </summary>
    Task<IReadOnlyList<Fixedfy.Domain.Notification.Notification>> ListPendingEmailAsync(
        int maxBatchSize,
        CancellationToken cancellationToken = default);
}
