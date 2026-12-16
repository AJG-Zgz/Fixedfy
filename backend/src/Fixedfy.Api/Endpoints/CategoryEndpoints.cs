using System.Security.Claims;
using Fixedfy.Api.Authorization;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Ticketing;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de taxonomía — CATEGORÍAS (spec 005, US-1…US-4). Api solo traduce HTTP ↔
/// comandos/queries y <c>Result</c> → ProblemDetails: la autorización la aplican las políticas
/// por permiso (lectura → <see cref="AuthorizationSetup.AuthenticatedPolicy"/>; mutaciones →
/// <c>Tenant:Configure</c>, AGENTS §13), el aislamiento vive en repos+convención (el repo filtra
/// por organización: id inexistente y cross-tenant devuelven el MISMO 404, sin oráculo) y las
/// reglas en Application/Domain. SIN endpoints de borrado (D2: solo <c>is-active</c>).
/// </summary>
/// <remarks>
/// El <c>tenant</c> NO viaja en la petición: Application lo toma de <c>ITenantContext</c>
/// (derivado del JWT, AGENTS §15). El <c>actor</c> sale EXCLUSIVAMENTE del claim <c>sub</c> del
/// access token validado y SOLO alimenta la auditoría (<c>TaxonomyAuditingBehavior</c>).
/// </remarks>
public static class CategoryEndpoints
{
    /// <summary>Monta <c>/api/v1/categories</c>.</summary>
    public static WebApplication MapCategoryEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var categories = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/categories")
            .WithTags("Ticketing");

        // US-1/US-2: lectura con sesión (membership activa); Reporter/Agent necesitan leer para
        // crear incidencias en 006 — NO exige Tenant:Configure. El primer GET de un tenant vacío
        // siembra los defaults (D3) y la respuesta ya los contiene. OperationId camel (estilo del
        // api-client generado; H-01 de T5).
        categories.MapGet("", ListAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("listCategories")
            .Produces<IReadOnlyList<CategoryResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // US-3: 201 Created + Location /api/v1/categories/{id} con el cuerpo creado.
        categories.MapPost("", CreateAsync)
            .RequireAuthorization(Permissions.TenantConfigure)
            .WithName("createCategory")
            .Accepts<CreateCategoryRequest>("application/json")
            .Produces<CategoryResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // US-4: PATCH parcial (200 con la entidad actualizada); cuerpo sin campos aplicables ⇒ 400.
        categories.MapPatch("/{id:guid}", UpdateAsync)
            .RequireAuthorization(Permissions.TenantConfigure)
            .WithName("updateCategory")
            .Accepts<UpdateCategoryRequest>("application/json")
            .Produces<CategoryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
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

        var result = await sender.Send(new ListCategoriesQuery(actorId), cancellationToken);
        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Ok(result.Value.Items.Select(ToResponse).ToList());
    }

    private static async Task<IResult> CreateAsync(
        CreateCategoryRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        // Carrera del índice único (árbitro final, H13): la traducción del conflicto llega como
        // excepción del repo cuando la precomprobación optimista no la vio; mismo contrato 409
        // que la precomprobación (sin oráculo de carrera). Semilla US-1: la captura equivalente
        // vive en el handler de la query (relectura idempotente), no aquí.
        Result<Category> result;
        try
        {
            result = await sender.Send(
                new CreateCategoryCommand(actorId, request.Name ?? string.Empty, request.Description),
                cancellationToken);
        }
        catch (CategoryNameConflictException)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, TaxonomyErrors.CategoryDuplicateName);
            return Results.Empty;
        }

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Created(
            $"/{ApiVersions.V1RoutePrefix}/categories/{result.Value.Id.Value}",
            ToResponse(result.Value));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateCategoryRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        Result<UpdatedCategory> result;
        try
        {
            result = await sender.Send(
                new UpdateCategoryCommand(actorId, id, request.Name, request.Description, request.IsActive),
                cancellationToken);
        }
        catch (CategoryNameConflictException)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, TaxonomyErrors.CategoryDuplicateName);
            return Results.Empty;
        }

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        // El contrato NO expone los Previous* del resultado (solo alimentan el diff de auditoría).
        return Results.Ok(ToResponse(result.Value.Category));
    }

    private static CategoryResponse ToResponse(Category category) => new(
        category.Id.Value,
        category.Name.Value,
        category.Description?.Value,
        category.IsActive,
        category.CreatedAt);

    /// <summary>
    /// El actor (y el tenant, validado por la política de sesión) salen SOLO del token; un
    /// <c>sub</c> ausente/inválido no es autoridad (patrón de <c>UserEndpoints</c>): 403 vacío
    /// que el writer convierte en ProblemDetails.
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
