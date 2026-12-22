using Fixedfy.Application.Messaging;
using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Notification.Queries;

/// <summary>Contador para el badge de la campana (spec 009, US-4): <c>GET /api/v1/notifications/unread-count</c>.</summary>
/// <param name="Count">Notificaciones in-app del PROPIO usuario con <c>ReadAt IS NULL</c>.</param>
public sealed record UnreadCount(int Count);

/// <summary>
/// Cuenta de no-leídas del PROPIO usuario (spec 009, US-4). El ownership lo aplica el repos
/// (recipient = actor del JWT) y el tenant <see cref="ITenantContext"/> (US-5). El
/// <paramref name="ActorId"/> NO viaja en la petición: llega por parámetro de Api desde el JWT
/// (AGENTS §15).
/// </summary>
public sealed record GetUnreadCountQuery(Guid ActorId) : IQuery<Result<UnreadCount>>;

public sealed class GetUnreadCountQueryValidator : AbstractValidator<GetUnreadCountQuery>
{
    public GetUnreadCountQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
    }
}

public sealed class GetUnreadCountQueryHandler(
    INotificationRepository notifications,
    ITenantContext tenantContext) : IRequestHandler<GetUnreadCountQuery, Result<UnreadCount>>
{
    public async Task<Result<UnreadCount>> Handle(GetUnreadCountQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<UnreadCount>(NotificationErrors.NoTenantContext);
        }

        var count = await notifications.CountAsync(
            OrganizationId.From(tenantId), request.ActorId, unreadOnly: true, cancellationToken);

        return Result.Success(new UnreadCount(count));
    }
}
