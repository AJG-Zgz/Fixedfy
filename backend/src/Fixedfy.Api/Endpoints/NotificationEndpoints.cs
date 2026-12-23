using System.Globalization;
using Fixedfy.Api.Authorization;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Messaging;
using Fixedfy.Application.Notification;
using Fixedfy.Application.Notification.Commands;
using Fixedfy.Application.Notification.Queries;
using Fixedfy.Domain.Notification.ValueObjects;
using MediatR;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints del FEED de notificaciones in-app (spec 009, US-4/US-5; tarea T3). Api solo traduce
/// HTTP ↔ queries/comandos y <c>Result</c> → ProblemDetails: la AUTORIZACIÓN es la política
/// "autenticado + membership usable + gates" (<see cref="AuthorizationSetup.AuthenticatedPolicy"/>,
/// MISMA que la de <c>transition</c> de 007 — el permiso de la spec §2, <c>Notification:ReadSelf</c>,
/// ES el ownership y NO se añade al catálogo de 003) y la segunda barrera la aplican los casos de
/// uso en Application (el query/command exige <c>RecipientUserId == actor del JWT</c> y el tenant
/// de <c>ITenantContext</c> — US-5: aislamiento cross-tenant y cross-user sin oráculo).
/// </summary>
/// <remarks>
/// <para>
/// El <c>actor</c> sale EXCLUSIVAMENTE del claim <c>sub</c> del access token validado (patrón
/// 005/006 — <see cref="IncidentEndpoints.TryGetActor"/>) y NUNCA del cuerpo/query; el
/// <c>recipient</c> del feed ES ese actor. La paginación kebab <c>?page&amp;pageSize</c> usa el
/// MISMO parseo del board de incidencias (<see cref="IncidentEndpoints.ParsePageValue"/>:
/// ausente → default 1/20; no numérico → 0 ⇒ el validador del query responde 400
/// <c>ValidationFailed</c>; límites finos 1..100 SOLO en Application). El total viaja SOLO en la
/// cabecera <c>X-Total-Count</c> (convención roadmap §4).
/// </para>
/// <para>
/// <c>?unread</c>: ausente/vacío → TODO el feed (el parámetro es tri-estado, contrato de
/// <see cref="ListNotificationsQuery"/>); <c>true</c>/<c>false</c> → filtro
/// <c>ReadAt IS NULL</c> o no; cualquier otro valor → 400 <c>ValidationFailed</c> (forma del
/// contrato, sin parseo silencioso).
/// </para>
/// <para>
/// <c>POST /{id}/read</c> es IDEMPOTENTE (spec §4: "ya leída → 204"): la regla vive en Domain
/// (<c>Notification.MarkRead</c>). 404 UNIFORME para inexistente/ajena/cross-tenant
/// (<c>Notification.NotFound</c>, sin oráculo — US-4/US-5) y 409
/// <c>NotificationInvalidTransition</c> por si una fila de canal email / estado no-Sent llegara
/// al endpoint (defensa: el feed solo sirve InApp+Sent, así que no debería ocurrir).
/// </para>
/// </remarks>
public static class NotificationEndpoints
{
    /// <summary>Monta <c>/api/v1/notifications</c>.</summary>
    public static WebApplication MapNotificationEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var notifications = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/notifications")
            .WithTags("Notifications");

        // US-4: feed PROPIO paginado (items kebab + X-Total-Count con el total del MISMO filtro
        // unread). El ownership lo aplica el query en Application (recipient = actor del JWT).
        notifications.MapGet("", ListAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("listNotifications")
            .Produces<NotificationListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // US-4: contador del badge de la campana (solo no leídas del propio usuario).
        notifications.MapGet("unread-count", GetUnreadCountAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("getUnreadNotificationsCount")
            .Produces<UnreadCountResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // US-4: marca de lectura IDEMPOTENTE (204 siempre que la fila sea propia/in-app/Sent).
        // 404 uniforme (inexistente ≡ ajena ≡ cross-tenant) y 409 defensivo de estado.
        notifications.MapPost("/{id:guid}/read", MarkReadAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("markNotificationRead")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!IncidentEndpoints.TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var query = httpContext.Request.Query;
        var unread = ParseUnreadFilter(httpContext);

        var result = await sender.Send(
            new ListNotificationsQuery(
                actorId,
                unread,
                IncidentEndpoints.ParsePageValue(query["page"], defaultValue: 1),
                IncidentEndpoints.ParsePageValue(query["pageSize"], defaultValue: 20)),
            cancellationToken);

        if (result.IsFailure)
        {
            // 403 Notification.NoTenantContext (defensa en profundidad) y 400 de forma
            // (defensiva: el validador FluentValidation ya anticipó page/pageSize).
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        var page = result.Value;

        // Cabecera del contrato US-4: el total EXACTO del feed (con el MISMO filtro unread).
        httpContext.Response.Headers["X-Total-Count"] =
            page.TotalCount.ToString(CultureInfo.InvariantCulture);

        return Results.Ok(new NotificationListResponse(
            page.Items.Select(ToItemResponse).ToList(),
            page.Page,
            page.PageSize));
    }

    private static async Task<IResult> GetUnreadCountAsync(
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!IncidentEndpoints.TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(new GetUnreadCountQuery(actorId), cancellationToken);
        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Ok(new UnreadCountResponse(result.Value.Count));
    }

    private static async Task<IResult> MarkReadAsync(
        Guid id,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!IncidentEndpoints.TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(new MarkNotificationReadCommand(actorId, id), cancellationToken);
        if (result.IsFailure)
        {
            // 404 uniforme (inexistente ≡ ajena ≡ cross-tenant, US-4/US-5), 409
            // NotificationInvalidTransition (defensa: canal email o estado no-Sent — el id
            // idempotente "ya leída" es éxito sin mutación en Domain), 400 defensiva de forma.
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.NoContent();
    }

    /// <summary>
    /// Filtro tri-estado de <c>?unread</c> (contrato de <see cref="ListNotificationsQuery"/>):
    /// ausente/vacío → <see langword="null"/> (TODO el feed); <c>true</c>/<c>false</c> → el
    /// valor; cualquier otro → 400 <c>ValidationFailed</c> (MISMA forma que el pipeline
    /// FluentValidation: código <c>ValidationFailed</c> + errors por campo kebab).
    /// </summary>
    private static bool? ParseUnreadFilter(HttpContext httpContext)
    {
        var raw = httpContext.Request.Query["unread"].FirstOrDefault();

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (bool.TryParse(raw, out var unread))
        {
            return unread;
        }

        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        throw new ValidationFailedException([new ValidationError("Unread", "Unread must be 'true' or 'false'")]);
    }

    /// <summary>
    /// Presentación del item (contrato §4): los enums de Domain viajan como STRINGS kebab-case
    /// de su nombre (<see cref="JsonSetup.Naming"/> — <c>incident-assigned</c>,
    /// <c>in-app</c>, <c>sent</c>), misma convención kebab que el resto del contrato JSON; los
    /// valores numéricos jamás salen del backend (decisión T3 para el consumo del web).
    /// </summary>
    private static NotificationItemResponse ToItemResponse(NotificationListItem item) => new(
        item.Id,
        JsonSetup.Naming.ConvertName(item.Type.ToString()),
        JsonSetup.Naming.ConvertName(item.Channel.ToString()),
        item.IncidentId,
        item.PayloadRef,
        JsonSetup.Naming.ConvertName(item.Status.ToString()),
        item.ReadAt,
        item.OccurredAt);
}
