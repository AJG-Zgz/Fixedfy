using Fixedfy.Application.Messaging;
using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Persistence;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Notification.Commands;

/// <summary>
/// Marca de lectura del feed in-app (spec 009, US-4): <c>POST /api/v1/notifications/&#123;id&#125;/read</c>.
/// <b>Idempotente</b> (según spec: "ya leída → 204"): la regla vive en Domain
/// (<c>Notification.MarkRead</c> — segunda llamada no-op exitosa); el permiso/ownership lo
/// aplica este handler como segunda barrera (la política de Api es la primera, T3): la lookup
/// exige <c>RecipientUserId == ActorId</c> (claim <c>sub</c> del JWT) — una notificación AJENA
/// es indistinguible de una inexistente → <see cref="NotificationErrors.NotFound"/> (404
/// uniforme, sin oráculo cross-tenant ni cross-user, US-4/US-5).
/// </summary>
/// <remarks>
/// El <paramref name="ActorId"/> y el tenant NUNCA viajan en la petición (AGENTS §15): el actor
/// llega por parámetro de Api desde el JWT y el tenant SIEMPRE de <see cref="ITenantContext"/>.
/// El <c>ActorId</c> del record es el destinatario exigido al repos (ownership). Persistencia vía
/// <see cref="IUnitOfWork.CommitAsync"/> (patrón 016): la llamada idempotente (sin mutación)
/// también commitea (save no-op, semántica uniforme de caso de uso — decisión documentada).
/// </remarks>
public sealed record MarkNotificationReadCommand(Guid ActorId, Guid NotificationId) : ICommand<Result>;

public sealed class MarkNotificationReadCommandValidator : AbstractValidator<MarkNotificationReadCommand>
{
    public MarkNotificationReadCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.NotificationId).NotEmpty();
    }
}

public sealed class MarkNotificationReadCommandHandler(
    INotificationRepository notifications,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock) : IRequestHandler<MarkNotificationReadCommand, Result>
{
    public async Task<Result> Handle(MarkNotificationReadCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure(NotificationErrors.NoTenantContext);
        }

        // Ownership en la propia lookup (404 uniforme: inexistente ≡ cross-tenant ≡ ajena).
        var notification = await notifications.GetAsync(
            NotificationId.From(request.NotificationId),
            OrganizationId.From(tenantId),
            request.ActorId,
            cancellationToken);

        if (notification is null)
        {
            return Result.Failure(NotificationErrors.NotFound);
        }

        // Regla en Domain (idempotente): Pending/Failed/Dead y canal Email → invalid
        // (T3 mapea por código a 409); ya leída → éxito sin mutación.
        var markResult = notification.MarkRead(clock.UtcNow);
        if (markResult.IsFailure)
        {
            return markResult;
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return Result.Success();
    }
}
