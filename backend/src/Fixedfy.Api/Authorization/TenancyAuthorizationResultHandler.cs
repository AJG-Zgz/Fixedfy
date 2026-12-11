using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Resources;
using Fixedfy.Api.Setup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Fixedfy.Api.Authorization;

/// <summary>
/// Result handler del middleware de autorización (spec 003, C-01/H6): los 403 de tenancy salen
/// como <c>application/problem+json</c> con el código PRECISO del motivo registrado por
/// <see cref="TenancyAuthorizationHandler"/> (<c>PasswordChangeRequired</c>, <c>NoActiveMembership</c>
/// o el genérico <c>Forbidden</c>, que no filtra permisos existentes). El 401 (challenge) conserva
/// el comportamiento de 002: StatusCodePages lo convierte en ProblemDetails localizado.
/// </summary>
public sealed class TenancyAuthorizationResultHandler(
    IProblemDetailsService problemDetailsService) : IAuthorizationMiddlewareResultHandler
{
    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext httpContext,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Challenged)
        {
            // Comportamiento por defecto de 002: challenge vacío sobre el esquema por defecto ⇒
            // StatusCodePages escribe el ProblemDetails 401 localizado (contrato intacto).
            await httpContext.ChallengeAsync();
            return;
        }

        if (authorizeResult.Forbidden)
        {
            await WriteForbiddenAsync(httpContext);
            return;
        }

        await next(httpContext);
    }

    private async Task WriteForbiddenAsync(HttpContext httpContext)
    {
        // Motivo registrado por el handler (si lo hubo); sin registro ⇒ 403 genérico (C-01).
        var code = httpContext.Items.TryGetValue(TenancyAuthorizationState.FailureItemKey, out var stored)
            && stored is string failureCode
                ? failureCode
                : FailureCodes.Forbidden;

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Detail = AuthTexts.TryGetDetail(code, AuthTexts.UICultureOf(httpContext), out var detail)
                ? detail
                : null,
        };

        problem.Extensions["code"] = code;

        var context = new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
        };

        // Título genérico localizado por código HTTP y correlación (mismo contrato que los demás 403).
        ProblemDetailsSetup.Customize(context);
        problem.Title ??= ReasonPhrases.GetReasonPhrase(StatusCodes.Status403Forbidden);

        httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
        await problemDetailsService.WriteAsync(context);
    }
}
