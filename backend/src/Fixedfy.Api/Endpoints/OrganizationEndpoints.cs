using System.Globalization;
using Fixedfy.Api.Contracts;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Messaging;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de tenancy — organizaciones (spec 003, US-1/D1). La capa Api solo traduce HTTP →
/// comando y <c>Result</c> → ProblemDetails; las reglas (unicidad, política de contraseñas,
/// rate-limit) viven en Application/Domain (AGENTS.md §2).
/// </summary>
public static class OrganizationEndpoints
{
    /// <summary>Metadato del endpoint de provisioning (uso interno de composición/tests).</summary>
    public const string ProvisionRoute = "/api/v1/organizations";

    /// <summary>Monta <c>POST /api/v1/organizations</c> (anónimo con rate-limit 5/60min/IP).</summary>
    public static WebApplication MapOrganizationEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/organizations")
            .WithTags("Organizations");

        group.MapPost("", ProvisionAsync)
            .AllowAnonymous()
            .WithName("ProvisionOrganization")
            .Accepts<ProvisionOrganizationRequest>("application/json")
            .Produces<ProvisionOrganizationResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> ProvisionAsync(
        ProvisionOrganizationRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        var command = new ProvisionOrganizationCommand(
            request.OrganizationName ?? string.Empty,
            request.Slug ?? string.Empty,
            request.AdminEmail ?? string.Empty,
            request.AdminPassword ?? string.Empty,
            httpContext.Connection.RemoteIpAddress?.ToString(),
            ClientUserAgent(httpContext));

        var result = await sender.Send(command, cancellationToken);
        if (result.IsFailure)
        {
            // Los 409/429 TAMBIÉN consumen cuota: el rate-limit corre ANTES de las precomprobaciones
            // en el handler, así que este mapeo no puede usarse como oráculo de slugs (US-1).
            await TenancyProblemWriter.WriteAsync(
                httpContext,
                result.Error,
                result.Error == TenancyErrors.RateLimitExceeded
                    ? TenancyProblemWriter.RetryAfterFrom(
                        authOptions.Value, authOptions.Value.RateLimitProvisioningWindowMinutes)
                    : null);

            return Results.Empty;
        }

        // 201 SIN Location (H10): la ruta GET /organizations/{id} no existe en MVP.
        return Results.Json(
            new ProvisionOrganizationResponse(
                result.Value.OrganizationId,
                result.Value.Name,
                result.Value.Slug,
                result.Value.CreatedAt),
            statusCode: StatusCodes.Status201Created);
    }

    private static string? ClientUserAgent(HttpContext httpContext)
    {
        var userAgent = httpContext.Request.Headers.UserAgent.ToString();
        if (userAgent.Length > AuthEndpoints.MaxUserAgentLength)
        {
            userAgent = userAgent[..AuthEndpoints.MaxUserAgentLength];
        }

        return string.IsNullOrWhiteSpace(userAgent) ? null : userAgent;
    }
}
