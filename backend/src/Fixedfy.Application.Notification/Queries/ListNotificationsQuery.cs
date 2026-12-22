using Fixedfy.Application.Messaging;
using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Notification.Queries;

/// <summary>
/// Read model del feed (spec 009, §4). Type/Channel/Status viajan TIPADOS (los enums de Domain);
/// la serialización kebab-case del contrato es presentación de Api (T3), ajena a Application.
/// Sin PII: solo ids, tipos, la reference si la hay y marcas de tiempo.
/// </summary>
/// <param name="Id">Identificador de la notificación.</param>
/// <param name="Type">Tipo de evento origen (<see cref="NotificationType"/>).</param>
/// <param name="Channel">Canal (<see cref="NotificationChannel"/>; el feed es in-app).</param>
/// <param name="Status">Estado de entrega (<see cref="NotificationStatus"/>).</param>
/// <param name="IncidentId">Guid opaco del incidente origen, si aplica.</param>
/// <param name="PayloadRef">Reference del incidente cuando el evento la lleva (solo IncidentCreated).</param>
/// <param name="OccurredAt">Instante del evento origen (orden del feed: DESC).</param>
/// <param name="ReadAt">Marca de lectura (null = no leída → badge).</param>
public sealed record NotificationListItem(
    Guid Id,
    NotificationType Type,
    NotificationChannel Channel,
    NotificationStatus Status,
    Guid? IncidentId,
    string? PayloadRef,
    DateTimeOffset OccurredAt,
    DateTimeOffset? ReadAt)
{
    public static NotificationListItem From(Fixedfy.Domain.Notification.Notification notification) => new(
        notification.Id.Value,
        notification.Type,
        notification.Channel,
        notification.Status,
        notification.IncidentId,
        notification.PayloadRef,
        notification.OccurredAt,
        notification.ReadAt);
}

/// <summary>Página del feed (spec US-4): <c>Items</c> + total para el header <c>X-Total-Count</c>.</summary>
/// <param name="Items">Notificaciones de la página (sin PII, ver <see cref="NotificationListItem"/>).</param>
/// <param name="Page">Página 1-based solicitada.</param>
/// <param name="PageSize">Tamaño de página aplicado.</param>
/// <param name="TotalCount">Total del feed (con el MISMO filtro unread que la página) → <c>X-Total-Count</c>.</param>
public sealed record NotificationPage(
    IReadOnlyList<NotificationListItem> Items,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>
/// Listado paginado del feed PROPIO del usuario (spec 009, US-4): <c>GET
/// /api/v1/notifications?unread=…&amp;page&amp;pageSize</c>. Orden de presentación:
/// <c>OccurredAt</c> DESC (más recientes primero; el repo no promete orden — determinista para
/// dual-BD). El ownership lo aplica el repos (recipient = actor del JWT) y el tenant
/// <see cref="ITenantContext"/> (US-5: aislamiento cross-tenant y cross-user).
/// </summary>
/// <remarks>
/// <paramref name="Unread"/>: null (sin parámetro) o false → TODO el feed; true → solo
/// no-leídas (<c>ReadAt IS NULL</c>). El <paramref name="ActorId"/> NO viaja en la petición:
/// llega por parámetro de Api desde el JWT (AGENTS §15).
/// </remarks>
public sealed record ListNotificationsQuery(Guid ActorId, bool? Unread = null, int Page = 1, int PageSize = 20)
    : IQuery<Result<NotificationPage>>;

public sealed class ListNotificationsQueryValidator : AbstractValidator<ListNotificationsQuery>
{
    public ListNotificationsQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        // Límites del contrato US-4 (idénticos a las listas de Ticketing): página ≥1, pageSize 1..100.
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListNotificationsQueryHandler(
    INotificationRepository notifications,
    ITenantContext tenantContext) : IRequestHandler<ListNotificationsQuery, Result<NotificationPage>>
{
    public async Task<Result<NotificationPage>> Handle(ListNotificationsQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<NotificationPage>(NotificationErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);
        var unreadOnly = request.Unread == true;

        var rows = await notifications.ListPagedAsync(
            organizationId, request.ActorId, unreadOnly, request.Page, request.PageSize, cancellationToken);
        var total = await notifications.CountAsync(
            organizationId, request.ActorId, unreadOnly, cancellationToken);

        // Orden de presentación US-4 (el repo no promete orden): OccurredAt DESC, desempate Id
        // DESC (determinista, sin collations del motor — dual-BD).
        var items = rows
            .OrderByDescending(notification => notification.OccurredAt)
            .ThenByDescending(notification => notification.Id.Value)
            .Select(NotificationListItem.From)
            .ToArray();

        return Result.Success(new NotificationPage(items, request.Page, request.PageSize, total));
    }
}
