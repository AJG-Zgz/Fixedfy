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
/// Endpoints de taxonomía — PRIORIDADES (spec 005, US-1…US-4). Mismo contrato que
/// <see cref="CategoryEndpoints"/> con <c>sort-order</c> (1..100, base del orden de presentación)
/// en lugar de descripción: lectura → <see cref="AuthorizationSetup.AuthenticatedPolicy"/>;
/// mutaciones → <c>Tenant:Configure</c>; 201 Created + Location en POST; PATCH parcial con 400
/// en cuerpo vacío; 404 IDÉNTICO para id inexistente y cross-tenant (sin oráculo). SIN
/// endpoints de borrado (D2).
/// </summary>
/// <remarks>
/// El <c>tenant</c> NO viaja en la petición (Application lo toma de <c>ITenantContext</c>, AGENTS
/// §15); el <c>actor</c> sale SOLO del claim <c>sub</c> y alimenta la auditoría. La semilla D3 es
/// independiente de la de categorías: un tenant con categorías pero sin prioridades las siembra
/// al primer GET de este recurso.
/// </remarks>
public static class PriorityEndpoints
{
    /// <summary>Monta <c>/api/v1/priorities</c>.</summary>
    public static WebApplication MapPriorityEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var priorities = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/priorities")
            .WithTags("Ticketing");

        priorities.MapGet("", ListAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("ListPriorities")
            .Produces<IReadOnlyList<PriorityResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        priorities.MapPost("", CreateAsync)
            .RequireAuthorization(Permissions.TenantConfigure)
            .WithName("CreatePriority")
            .Accepts<CreatePriorityRequest>("application/json")
            .Produces<PriorityResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        priorities.MapPatch("/{id:guid}", UpdateAsync)
            .RequireAuthorization(Permissions.TenantConfigure)
            .WithName("UpdatePriority")
            .Accepts<UpdatePriorityRequest>("application/json")
            .Produces<PriorityResponse>(StatusCodes.Status200OK)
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

        var result = await sender.Send(new ListPrioritiesQuery(actorId), cancellationToken);
        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Ok(result.Value.Items.Select(ToResponse).ToList());
    }

    private static async Task<IResult> CreateAsync(
        CreatePriorityRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        // Carrera del índice único: mismo contrato 409 que la precomprobación (ver CategoryEndpoints).
        Result<Priority> result;
        try
        {
            result = await sender.Send(
                new CreatePriorityCommand(
                    actorId,
                    request.Name ?? string.Empty,
                    request.SortOrder ?? 0),
                cancellationToken);
        }
        catch (PriorityNameConflictException)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, TaxonomyErrors.PriorityDuplicateName);
            return Results.Empty;
        }

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Created(
            $"/{ApiVersions.V1RoutePrefix}/priorities/{result.Value.Id.Value}",
            ToResponse(result.Value));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdatePriorityRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        Result<UpdatedPriority> result;
        try
        {
            result = await sender.Send(
                new UpdatePriorityCommand(actorId, id, request.Name, request.SortOrder, request.IsActive),
                cancellationToken);
        }
        catch (PriorityNameConflictException)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, TaxonomyErrors.PriorityDuplicateName);
            return Results.Empty;
        }

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Ok(ToResponse(result.Value.Priority));
    }

    private static PriorityResponse ToResponse(Priority priority) => new(
        priority.Id.Value,
        priority.Name.Value,
        priority.SortOrder.Value,
        priority.IsActive,
        priority.CreatedAt);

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
