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
using Fixedfy.Domain.Ticketing.ValueObjects;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de incidencias — TICKETING (spec 006, US-1…US-3). Api solo traduce HTTP ↔
/// comandos/queries y <c>Result</c> → ProblemDetails: la autorización la aplican las políticas
/// por permiso (<see cref="Permissions.IncidentCreate"/> para crear;
/// <see cref="Permissions.IncidentView"/> para leer — ambos del catálogo 003, sin permisos
/// nuevos), el aislamiento vive en repos+convención (detalle: id inexistente y cross-tenant
/// devuelven el MISMO 404 <c>IncidentNotFound</c>, sin oráculo; lista: filtro global por
/// organización) y las reglas en Application/Domain. Los gates heredados de 003/004
/// (PasswordChangeRequired/TwoFactorRequired) van dentro de TODAS las políticas de permiso.
/// </summary>
/// <remarks>
/// El <c>tenant</c> NO viaja en la petición: Application lo toma de <c>ITenantContext</c>
/// (derivado del JWT, AGENTS §15). El <c>actor</c> sale EXCLUSIVAMENTE del claim <c>sub</c> del
/// access token validado (patrón 005) y alimenta el comando (auditoría + CreatedBy). El cuerpo
/// 201 se compone AQUÍ (el handler devuelve la entidad raíz) con el enriquecimiento por
/// <see cref="IIncidentReadEnricher"/> (nombres de taxonomía + email del creador, D6/D8) sobre el
/// tenant del token: Api nunca inventa datos y el join queda acotado a la organización.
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
        // El total viaja SOLO en la cabecera X-Total-Count (convención roadmap §4).
        incidents.MapGet("", ListAsync)
            .RequireAuthorization(Permissions.IncidentView)
            .WithName("listIncidents")
            .Produces<IncidentListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // US-1: 201 Created + Location /api/v1/incidents/{id} con el cuerpo completo. Errores:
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

        // US-3: detalle read-only (D7) con cuerpo completo (incluida la descripción Markdown
        // cruda — el render seguro es de presentación, D2). 404 UNIFORME sin oráculo.
        incidents.MapGet("/{id:guid}", GetAsync)
            .RequireAuthorization(Permissions.IncidentView)
            .WithName("getIncident")
            .Produces<IncidentResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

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

        return Results.Ok(ToResponse(result.Value));
    }

    private static IncidentResponse ToResponse(IncidentDetail detail) => new(
        detail.Id,
        detail.Reference,
        detail.Title,
        detail.Description,
        detail.Status,
        detail.CategoryId,
        detail.CategoryName,
        detail.PriorityId,
        detail.PriorityName,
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
        item.CreatedAt);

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
