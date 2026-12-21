using System.Globalization;
using System.Security.Claims;
using Fixedfy.Api.Authorization;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de incidencias — TICKETING (specs 006 US-1…US-3 y 007 US-1…US-4). Api solo traduce
/// HTTP ↔ comandos/queries y <c>Result</c> → ProblemDetails: la autorización la aplican las
/// políticas por permiso (create/view/assign/comment del catálogo 003, sin permisos nuevos) y,
/// para <c>transition</c>, la MATRIZ DE ROLES D2 en Application (ver decisión ratificada abajo),
/// el aislamiento vive en repos+convención (detalle: id inexistente y cross-tenant devuelven el
/// MISMO 404 <c>IncidentNotFound</c>, sin oráculo; lista: filtro global por organización) y las
/// reglas en Application/Domain. Los gates heredados de 003/004
/// (PasswordChangeRequired/TwoFactorRequired) van dentro de TODAS las políticas de permiso.
/// </summary>
/// <remarks>
/// <para>
/// El <c>tenant</c> NO viaja en la petición: Application lo toma de <c>ITenantContext</c>
/// (derivado del JWT, AGENTS §15). El <c>actor</c> sale EXCLUSIVAMENTE del claim <c>sub</c> del
/// access token validado (patrón 005) y alimenta el comando (auditoría + CreatedBy). El cuerpo
/// 201 se compone AQUÍ (el handler devuelve la entidad raíz) con el enriquecimiento por
/// <see cref="IIncidentReadEnricher"/> (nombres de taxonomía + email del creador, D6/D8) sobre el
/// tenant del token: Api nunca inventa datos y el join queda acotado a la organización.
/// </para>
/// <para>
/// <b>Spec 007 (T4a, decisión RATIFICADA por el orquestador)</b>: el endpoint
/// <c>POST /{id}/transition</c> se gatea con la policy de MEMBER autenticado
/// (<see cref="AuthorizationSetup.AuthenticatedPolicy"/> — autenticado + membership activa +
/// gates heredados, la MISMA que usan las lecturas de 006 antes del permiso) y NO con
/// <c>Incident:Transition</c>: el catálogo de 003 no otorga ese permiso al Reporter y una policy
/// estricta bloquearía la confirmación de cierre y la reapertura (D2/US-1). La AUTORIZACIÓN REAL
/// es la matriz D2 que aplica el handler en Application (Reporter sobre una arista de operador →
/// 403 <c>TransitionForbidden</c>; probada por tests negativos). <c>assign</c> conserva
/// <c>Incident:Assign</c> y <c>comments</c> conserva <c>Incident:Comment</c> (la marca
/// <c>is-internal</c> exige además <c>Incident:CommentInternal</c> — la re-valida el comando →
/// 403, D9).
/// </para>
/// </remarks>
public static class IncidentEndpoints
{
    /// <summary>Monta <c>/api/v1/incidents</c>.</summary>
    public static WebApplication MapIncidentEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var incidents = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/incidents")
            .WithTags("Ticketing");

        // US-2: board compartido del tenant (D3). Paginación kebab ?page&pageSize con defaults
        // 1/20; límites (página ≥1, pageSize 1..100) los aplica el validador del query → 400.
        // El total viaja SOLO en la cabecera X-Total-Count (convención roadmap §4). 007: los
        // items ganan assigned-to/assigned-to-email (modificación NO breaking, spec §5).
        incidents.MapGet("", ListAsync)
            .RequireAuthorization(Permissions.IncidentView)
            .WithName("listIncidents")
            .Produces<IncidentListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // US-1 (006): 201 Created + Location /api/v1/incidents/{id} con el cuerpo completo. Errores:
        // 400 de forma (ValidationFailed; defensivo Incident.Invalid* de Domain), 403 sin
        // permiso/QuotaExceeded (vía IExceptionHandler), 422 de taxonomía (D6, uniforme).
        incidents.MapPost("", CreateAsync)
            .RequireAuthorization(Permissions.IncidentCreate)
            .WithName("createIncident")
            .Accepts<CreateIncidentRequest>("application/json")
            .Produces<IncidentResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // US-3 (006) extendido por 007 (US-4): detalle read-only con cuerpo completo + ciclo de
        // vida (assigned-to/assigned-at), conversación (internos filtrados por permiso en
        // Application, D9 en lectura) y timeline (proyección del AuditLog, D4). 404 UNIFORME.
        incidents.MapGet("/{id:guid}", GetAsync)
            .RequireAuthorization(Permissions.IncidentView)
            .WithName("getIncident")
            .Produces<IncidentDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // US-1 (007): transición de estado. Gate RATIFICADO (ver remarks de la clase): policy de
        // member autenticado; la matriz D2 en Application es la autorización real. 200 con la
        // incidencia YA mutada; 409 InvalidTransition (máquina D5 + guard de concurrencia +
        // D8 comentarios en Closed), 404 uniforme, 400 de forma.
        incidents.MapPost("/{id:guid}/transition", TransitionAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("transitionIncident")
            .Accepts<TransitionIncidentRequest>("application/json")
            .Produces<IncidentStateResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        // US-2 (007): asignación manual o round-robin (D3). Permiso Incident:Assign (Reporter →
        // 403 de política; segunda barrera AssignForbidden en Application). 409
        // AlreadyAssigned (D7) y 422 InvalidAssignee/EmptyAgentPool (uniforme, sin oráculo).
        incidents.MapPost("/{id:guid}/assign", AssignAsync)
            .RequireAuthorization(Permissions.IncidentAssign)
            .WithName("assignIncident")
            .Accepts<AssignIncidentRequest>("application/json")
            .Produces<IncidentStateResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        // US-3 (007): comentario público o interno (D8/D9). Permiso Incident:Comment; la marca
        // is-internal la re-valida el comando (403 InternalCommentForbidden sin el permiso de
        // interno). 201 Created + Location …/{id}/comments/{commentId} (contrato §5).
        incidents.MapPost("/{id:guid}/comments", AddCommentAsync)
            .RequireAuthorization(Permissions.IncidentComment)
            .WithName("createIncidentComment")
            .Accepts<AddIncidentCommentRequest>("application/json")
            .Produces<IncidentCommentResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        return app;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        // Defaults US-2 (1/20); valores presentes pero no numéricos → 0: el validador del query
        // los rechaza con 400 ValidationFailed (contrato único de forma, sin parsing silencioso).
        var query = httpContext.Request.Query;
        var result = await sender.Send(
            new ListIncidentsQuery(
                actorId,
                ParsePageValue(query["page"], defaultValue: 1),
                ParsePageValue(query["pageSize"], defaultValue: 20)),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        var page = result.Value;

        // Cabecera del contrato US-2: el total EXACTO del tenant (el cuerpo lleva page/page-size).
        httpContext.Response.Headers["X-Total-Count"] =
            page.Total.ToString(CultureInfo.InvariantCulture);

        return Results.Ok(new IncidentListResponse(
            page.Items.Select(ToListItemResponse).ToList(),
            page.Page,
            page.PageSize));
    }

    private static async Task<IResult> CreateAsync(
        CreateIncidentRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(
            new CreateIncidentCommand(
                actorId,
                request.Title ?? string.Empty,
                request.Description ?? string.Empty,
                request.CategoryId ?? Guid.Empty,
                request.PriorityId ?? Guid.Empty),
            cancellationToken);

        if (result.IsFailure)
        {
            // 422 InvalidCategory/InvalidPriority (D6, uniforme), 400 de forma defensiva,
            // 500 ReferenceConflict/Reference.* (señal de bug con código estable): writer.
            // La cuota NO pasa por aquí: QuotaExceededException → IExceptionHandler → 403.
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        // Cuerpo 201 (US-1): el handler devuelve la RAIZ; Api compone el cuerpo completo con el
        // enriquecimiento (D6/D8) sobre el tenant del token. Sin tenant resuelto aquí sería una
        // contradicción de composición (la política de sesión lo exige antes) — 403 defensivo.
        var incident = result.Value;
        var organizationId = httpContext.RequestServices.GetRequiredService<ITenantContext>()
            .TenantId is { } tenantId
            ? OrganizationId.From(tenantId)
            : null;
        if (organizationId is null)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, IncidentErrors.NoTenantContext);
            return Results.Empty;
        }

        var enricher = httpContext.RequestServices.GetRequiredService<IIncidentReadEnricher>();
        var enrichment = await enricher.EnrichAsync(organizationId, [incident], cancellationToken);

        return Results.Created(
            $"/{ApiVersions.V1RoutePrefix}/incidents/{incident.Id.Value}",
            new IncidentResponse(
                incident.Id.Value,
                incident.Reference.Value,
                incident.Title.Value,
                incident.DescriptionMarkdown.Value,
                incident.Status.Value,
                incident.CategoryId.Value,
                enrichment.CategoryNames.GetValueOrDefault(incident.CategoryId.Value, string.Empty),
                incident.PriorityId.Value,
                enrichment.PriorityNames.GetValueOrDefault(incident.PriorityId.Value, string.Empty),
                incident.CreatedBy.Value,
                enrichment.UserEmails.GetValueOrDefault(incident.CreatedBy.Value, string.Empty),
                incident.CreatedAt,
                incident.UpdatedAt));
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(new GetIncidentQuery(actorId, id), cancellationToken);
        if (result.IsFailure)
        {
            // 404 UNIFORME (US-3): id inexistente ≡ cross-tenant (Incident.NotFound).
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Ok(ToDetailResponse(result.Value));
    }

    // ------------------------------------------------------------------ Spec 007 (T4a): ciclo de vida

    /// <summary>
    /// US-1: transición de estado. El <c>to</c> kebab viaja en el cuerpo; la máquina D5, la matriz
    /// de roles D2, el guard de concurrencia y el bloqueo de comentarios en Closed (D8) viven en
    /// Application/Domain — aquí solo 404/409/403 → ProblemDetails y 200 con la incidencia mutada.
    /// </summary>
    private static async Task<IResult> TransitionAsync(
        Guid id,
        TransitionIncidentRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(
            new TransitionIncidentCommand(actorId, id, request.To ?? string.Empty),
            cancellationToken);
        if (result.IsFailure)
        {
            // 409 Incident.InvalidTransition (máquina D5 + perdedora de carrera paralela + D8),
            // 403 TransitionForbidden (matriz D2), 404 uniforme, 400 InvalidTargetStatus
            // (defensivo: el validador FluentValidation lo anticipa).
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return await ComposeStateResponseAsync(httpContext, result.Value.Incident, cancellationToken);
    }

    /// <summary>
    /// US-2: asignación manual (assignee-id) o round-robin (auto, D3) — XOR la aplica el
    /// validador del comando (400). D7 (ya asignada → 409), el pool y el contador viven en
    /// Application; 422 InvalidAssignee/EmptyAgentPool uniformes (sin oráculo de membresía).
    /// </summary>
    private static async Task<IResult> AssignAsync(
        Guid id,
        AssignIncidentRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        // Auto ausente ⇒ manual (el validador del comando exige entonces assignee-id → 400).
        var result = await sender.Send(
            new AssignIncidentCommand(actorId, id, request.AssigneeId, request.Auto ?? false),
            cancellationToken);
        if (result.IsFailure)
        {
            // 409 AlreadyAssigned (D7; el 409 precede determinista al 422), 422
            // InvalidAssignee/EmptyAgentPool, 403 AssignForbidden, 404 uniforme, 400 de forma.
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return await ComposeStateResponseAsync(httpContext, result.Value, cancellationToken);
    }

    /// <summary>
    /// US-3: comentario público o interno. La marca is-internal exige el permiso de interno
    /// (re-validado por el comando → 403, D9); D8 bloquea comentar en Closed (409, mismo código
    /// InvalidTransition que la máquina). 201 + Location con el comentario creado: el email del
    /// autor NO va aquí (el comando devuelve la hija; el email lo resuelve el DETALLE por join).
    /// </summary>
    private static async Task<IResult> AddCommentAsync(
        Guid id,
        AddIncidentCommentRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(
            new AddIncidentCommentCommand(actorId, id, request.Body ?? string.Empty, request.IsInternal ?? false),
            cancellationToken);
        if (result.IsFailure)
        {
            // 409 InvalidTransition (D8), 403 InternalCommentForbidden (D9), 404 uniforme, 400
            // de forma (ValidationFailed primera línea; defensivo CommentBody.* → BadRequest).
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        var comment = result.Value;
        return Results.Created(
            $"/{ApiVersions.V1RoutePrefix}/incidents/{id}/comments/{comment.Id.Value}",
            new IncidentCommentResponse(
                comment.Id.Value,
                id,
                comment.AuthorId.Value,
                comment.Body.Value,
                comment.IsInternal,
                comment.CreatedAt));
    }

    /// <summary>
    /// Cuerpo 200 de transition/assign (spec 007): la incidencia YA mutada + enriquecimiento
    /// habitual (D6/D8) sobre el tenant del token. Sin tenant resuelto aquí sería una
    /// contradicción de composición (la política de sesión lo exige antes) — 403 defensivo
    /// (patrón del 201 de CreateAsync).
    /// </summary>
    private static async Task<IResult> ComposeStateResponseAsync(
        HttpContext httpContext,
        Incident incident,
        CancellationToken cancellationToken)
    {
        var organizationId = httpContext.RequestServices.GetRequiredService<ITenantContext>()
            .TenantId is { } tenantId
            ? OrganizationId.From(tenantId)
            : null;
        if (organizationId is null)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, IncidentErrors.NoTenantContext);
            return Results.Empty;
        }

        var enricher = httpContext.RequestServices.GetRequiredService<IIncidentReadEnricher>();
        var enrichment = await enricher.EnrichAsync(organizationId, [incident], cancellationToken);

        return Results.Ok(ToStateResponse(incident, enrichment));
    }

    private static IncidentStateResponse ToStateResponse(Incident incident, IncidentEnrichment enrichment) => new(
        incident.Id.Value,
        incident.Reference.Value,
        incident.Title.Value,
        incident.DescriptionMarkdown.Value,
        incident.Status.Value,
        incident.CategoryId.Value,
        enrichment.CategoryNames.GetValueOrDefault(incident.CategoryId.Value, string.Empty),
        incident.PriorityId.Value,
        enrichment.PriorityNames.GetValueOrDefault(incident.PriorityId.Value, string.Empty),
        incident.AssignedTo?.Value,
        incident.AssignedAt,
        incident.CreatedBy.Value,
        enrichment.UserEmails.GetValueOrDefault(incident.CreatedBy.Value, string.Empty),
        incident.CreatedAt,
        incident.UpdatedAt);

    private static IncidentDetailResponse ToDetailResponse(IncidentDetail detail) => new(
        detail.Id,
        detail.Reference,
        detail.Title,
        detail.Description,
        detail.Status,
        detail.CategoryId,
        detail.CategoryName,
        detail.PriorityId,
        detail.PriorityName,
        detail.AssignedTo,
        detail.AssignedToEmail,
        detail.AssignedAt,
        detail.Comments
            .Select(comment => new IncidentCommentItemResponse(
                comment.Id,
                comment.AuthorId,
                comment.AuthorEmail,
                comment.Body,
                comment.IsInternal,
                comment.CreatedAt))
            .ToArray(),
        detail.Timeline
            .Select(entry => new IncidentTimelineEntryResponse(
                entry.At,
                entry.Action,
                entry.ActorEmail,
                entry.Summary))
            .ToArray(),
        detail.CreatedBy,
        detail.CreatedByEmail,
        detail.CreatedAt,
        detail.UpdatedAt);

    private static IncidentListItemResponse ToListItemResponse(IncidentListItem item) => new(
        item.Id,
        item.Reference,
        item.Title,
        item.Status,
        item.CategoryId,
        item.CategoryName,
        item.PriorityId,
        item.PriorityName,
        item.CreatedBy,
        item.CreatedByEmail,
        item.CreatedAt,
        item.AssignedTo,
        item.AssignedToEmail);

    /// <summary>
    /// Valor de paginación de la query string: ausente/vacío → default del contrato (1/20);
    /// presente pero no numérico → 0 (el validador del query responde 400 ValidationFailed).
    /// Los límites FINOS (≥1, ≤100) NO se duplican aquí: viven SOLO en el validador de
    /// Application (AGENTS §2: la regla vive en Application; Api no la replica).
    /// </summary>
    private static int ParsePageValue(string? value, int defaultValue)
    {
        if (string.IsNullOrEmpty(value))
        {
            return defaultValue;
        }

        return int.TryParse(value, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    /// <summary>
    /// El actor (y el tenant, validado por la política de sesión) salen SOLO del token; un
    /// <c>sub</c> ausente/inválido no es autoridad (patrón 005): 403 vacío que el writer convierte
    /// en ProblemDetails.
    /// </summary>
    private static bool TryGetActor(ClaimsPrincipal principal, out Guid actorId)
    {
        actorId = Guid.Empty;

        if (principal.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        return Guid.TryParse(principal.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out actorId)
            && actorId != Guid.Empty;
    }
}
