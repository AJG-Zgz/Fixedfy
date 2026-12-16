using System.Globalization;
using Fixedfy.Api.Resources;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Traducción de <c>Result</c> de tenancy a <c>application/problem+json</c> (spec 003 §5):
/// estado HTTP + código corto del contrato + <c>detail</c> localizado ES/EN, sin PII y sin
/// filtrar existencias entre organizaciones (F-01: el 409 de email es genérico; el 404 no
/// revela ids ajenos).
/// </summary>
/// <remarks>
/// <para>
/// Mapa de estados (AGENTS §4 / spec §5): <c>SlugTaken/EmailNotAvailable/SelfManagement</c> →
/// 409; <c>LastActiveAdmin</c> → 422; <c>UserNotFound/OrganizationNotFound</c> → 404;
/// <c>InvalidSlug/WeakPassword/InvalidRole/InvalidName</c> → 400; <c>Forbidden</c> → 403;
/// <c>ProvisionRateLimited/RateLimitExceeded</c> → 429 con cabecera <c>Retry-After</c>;
/// <c>InvalidTransition</c> → 409 (conflicto de estado); <c>PasswordChangeNotRequired</c> → 409.
/// Los códigos de 002 (<c>Auth.*</c>) se reutilizan en change-password (401/403/429) con sus
/// textos de <see cref="AuthTexts"/>.
/// </para>
/// <para>
/// El <c>code</c> del contrato NO distingue si el slug/email ya existía en otra organización:
/// el cuerpo es idéntico ante "aquí" y "en otra org" (F-01/H9; no es oráculo).
/// </para>
/// </remarks>
public static class TenancyProblemWriter
{
    public static async Task WriteAsync(
        HttpContext httpContext,
        Error error,
        TimeSpan? retryAfter = null)
    {
        var (statusCode, code) = Map(error);

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Detail = LocalizedDetail(code, httpContext),
        };

        problem.Extensions["code"] = code;

        if (statusCode == StatusCodes.Status429TooManyRequests)
        {
            var seconds = (int)Math.Max(1, (retryAfter ?? TimeSpan.FromMinutes(1)).TotalSeconds);
            httpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        var context = new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
        };

        // Título genérico localizado por código HTTP y correlación (los códigos convencionales).
        ProblemDetailsSetup.Customize(context);
        problem.Title ??= ReasonPhrases.GetReasonPhrase(statusCode);

        httpContext.Response.StatusCode = statusCode;
        await httpContext.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(context);
    }

    /// <summary>Estado HTTP y código corto del contrato para un error de tenancy/auth/dominio.</summary>
    public static (int Status, string Code) Map(Error error)
    {
        // --- Tenancy (Application.Identity.TenancyErrors) ---
        if (error == TenancyErrors.SlugTaken)
        {
            return (StatusCodes.Status409Conflict, "SlugTaken");
        }

        if (error == TenancyErrors.EmailNotAvailable)
        {
            return (StatusCodes.Status409Conflict, "EmailNotAvailable");
        }

        if (error == TenancyErrors.Forbidden)
        {
            return (StatusCodes.Status403Forbidden, "Forbidden");
        }

        if (error == TenancyErrors.SelfManagement)
        {
            return (StatusCodes.Status409Conflict, "SelfManagement");
        }

        if (error == TenancyErrors.UserNotFound)
        {
            return (StatusCodes.Status404NotFound, "UserNotFound");
        }

        if (error == TenancyErrors.OrganizationNotFound)
        {
            return (StatusCodes.Status404NotFound, "OrganizationNotFound");
        }

        if (error == TenancyErrors.RateLimitExceeded)
        {
            return (StatusCodes.Status429TooManyRequests, "RateLimitExceeded");
        }

        if (error == TenancyErrors.RateLimiterUnavailable)
        {
            return (StatusCodes.Status503ServiceUnavailable, "RateLimiterUnavailable");
        }

        // --- Invariantes de dominio (los VOs son la fuente; Api agrupa por contrato) ---
        if (error.Code.StartsWith("Slug.", StringComparison.Ordinal))
        {
            return (StatusCodes.Status400BadRequest, "InvalidSlug");
        }

        if (error.Code.StartsWith("Password.", StringComparison.Ordinal))
        {
            return (StatusCodes.Status400BadRequest, "WeakPassword");
        }

        if (error.Code.StartsWith("Role.", StringComparison.Ordinal))
        {
            return (StatusCodes.Status400BadRequest, "InvalidRole");
        }

        if (error.Code == "Organization.InvalidName")
        {
            return (StatusCodes.Status400BadRequest, "InvalidName");
        }

        if (error.Code == "Organization.LastActiveAdmin")
        {
            return (StatusCodes.Status422UnprocessableEntity, "LastActiveAdmin");
        }

        if (error.Code == "Organization.UserAlreadyMember")
        {
            // Defensivo (la precomprobación de F-01 lo evita): misma semántica genérica.
            return (StatusCodes.Status409Conflict, "EmailNotAvailable");
        }

        if (error.Code == "Organization.MembershipNotFound")
        {
            return (StatusCodes.Status404NotFound, "UserNotFound");
        }

        if (error.Code == "Membership.InvalidTransition")
        {
            return (StatusCodes.Status409Conflict, "InvalidTransition");
        }

        if (error.Code == "Membership.PasswordChangeNotRequired")
        {
            return (StatusCodes.Status409Conflict, "PasswordChangeNotRequired");
        }

        // --- Errores de auth reutilizados en change-password (002) ---
        if (error == AuthErrors.InvalidCredentials)
        {
            return (StatusCodes.Status401Unauthorized, "InvalidCredentials");
        }

        if (error == AuthErrors.NoActiveMembership)
        {
            return (StatusCodes.Status403Forbidden, "NoActiveMembership");
        }

        // ------------------------------------------------------------------ Spec 004 (T5/H-12): 2FA
        //
        // Los 409 de conflicto de estado 2FA y el 422 del dominio van por aquí (TenancyProblemWriter
        // soporta más códigos y Retry-After); los 401 del challenge son UNIFORMES: usado/expirado/
        // ajeno/2FA desactivada ⇒ el mismo TwoFactorTokenInvalid (S-11, sin oráculo). El 403 del
        // gate (TwoFactorRequired) lo escribe TenancyAuthorizationResultHandler con el mismo recurso.

        if (error == AuthErrors.TwoFactorAlreadyEnabled || error == AuthErrors.TwoFactorNotPending)
        {
            return (StatusCodes.Status409Conflict, Short(error));
        }

        if (error == AuthErrors.TwoFactorNotEnabled || error == AuthErrors.TwoFactorMandatory)
        {
            return (StatusCodes.Status409Conflict, Short(error));
        }

        // El código TOTP/recuperación incorrecto es 400 en TODOS los comandos (activate,
        // regenerate, disable, delete y verify); el challenge inválido es 401 (credencial, no forma).
        if (error == AuthErrors.TwoFactorCodeInvalid)
        {
            return (StatusCodes.Status400BadRequest, "TwoFactorCodeInvalid");
        }

        if (error == AuthErrors.TwoFactorTokenInvalid)
        {
            return (StatusCodes.Status401Unauthorized, "TwoFactorTokenInvalid");
        }

        if (error == AuthErrors.TwoFactorLocked)
        {
            return (StatusCodes.Status403Forbidden, "TwoFactorLocked");
        }

        // El gate es 403; si algún comando lo devolviera (defensivo) la semántica es la misma.
        if (error == AuthErrors.TwoFactorRequired)
        {
            return (StatusCodes.Status403Forbidden, "TwoFactorRequired");
        }

        if (error == AuthErrors.RateLimitExceeded)
        {
            return (StatusCodes.Status429TooManyRequests, "RateLimitExceeded");
        }

        if (error == AuthErrors.RateLimiterUnavailable)
        {
            return (StatusCodes.Status503ServiceUnavailable, "RateLimiterUnavailable");
        }

        // Defecto genérico: sin filtrar la clave interna (ni existencia ni causa).
        return (StatusCodes.Status400BadRequest, "BadRequest");
    }

    /// <summary>Código corto del contrato (<c>Auth.X</c> → <c>X</c>).</summary>
    private static string Short(Error error)
        => error.Code.StartsWith("Auth.", StringComparison.Ordinal)
            ? error.Code["Auth.".Length..]
            : error.Code;

    private static string? LocalizedDetail(string code, HttpContext httpContext)
        => AuthTexts.TryGetDetail(code, AuthTexts.UICultureOf(httpContext), out var detail)
            ? detail
            : null;

    /// <summary>Ventana de rate limit en segundos para la cabecera <c>Retry-After</c>.</summary>
    public static TimeSpan RetryAfterFrom(AuthOptions options, int windowMinutes)
        => TimeSpan.FromMinutes(Math.Max(1, windowMinutes));
}
