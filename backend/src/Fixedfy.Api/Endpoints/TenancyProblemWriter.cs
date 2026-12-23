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
/// textos de <see cref="AuthTexts"/>. Spec 008: familia <c>Attachment.*</c> →
/// <c>AttachmentTooLarge</c> (413) / <c>AttachmentInvalidType</c> (415) / <c>AttachmentInvalidSize</c>
/// (422) / <c>UploadForbidden</c> (403), con textos de <see cref="AttachmentTexts"/>; forma → 400
/// genérico.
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

    /// <summary>
    /// Estado HTTP y código corto del contrato para un error de tenancy/auth/dominio/taxonomía.
    /// </summary>
    /// <remarks>
    /// Sección Ticketing (spec 005, T4 — contrato entregado por T2/T3 en
    /// <c>TaxonomyErrors</c>): <c>Category.DuplicateName</c>/<c>Priority.DuplicateName</c> → 409
    /// con códigos <c>CategoryDuplicateName</c>/<c>PriorityDuplicateName</c>;
    /// <c>Category.NotFound</c>/<c>Priority.NotFound</c> → 404 IDÉNTICO para id inexistente y
    /// cross-tenant (sin oráculo); el límite es un error de DOMAIN (<c>Taxonomy.LimitExceeded</c>)
    /// → 422 <c>TaxonomyLimitExceeded</c>; <c>Ticketing.NoTenantContext</c> es defensa en
    /// profundidad (la política de sesión nunca deja pasar peticiones sin tenant resuelto) →
    /// 403 <c>Forbidden</c>. Los 409 de carrera del índice único llegan aquí vía la captura de
    /// <c>CategoryNameConflictException</c>/<c>PriorityNameConflictException</c> en los endpoints,
    /// con el MISMO código que la precomprobación (mismo contrato, sin oráculo de carrera).
    /// </remarks>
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

        // ------------------------------------------------------------------ Spec 005 (T4): taxonomía
        //
        // Los mapeos repiten el esquema del negocio: 409 de conflicto de datos (duplicado), 404
        // UNIFORME (inexistente y cross-tenant devuelven el MISMO error — el repo filtra por
        // organización y devuelve null en ambos casos), 422 de regla de dominio (el límite es
        // código de DOMAIN Taxonomy.LimitExceeded, fuente única) y 403 de defensa en profundidad.
        if (error.Code.StartsWith("Category.", StringComparison.Ordinal))
        {
            return error.Code == "Category.NotFound"
                ? (StatusCodes.Status404NotFound, "CategoryNotFound")
                : error.Code == "Category.DuplicateName"
                    ? (StatusCodes.Status409Conflict, "CategoryDuplicateName")
                    : (StatusCodes.Status400BadRequest, "BadRequest"); // forma del VO (defensa: FV la valida antes)
        }

        if (error.Code.StartsWith("Priority.", StringComparison.Ordinal))
        {
            return error.Code == "Priority.NotFound"
                ? (StatusCodes.Status404NotFound, "PriorityNotFound")
                : error.Code == "Priority.DuplicateName"
                    ? (StatusCodes.Status409Conflict, "PriorityDuplicateName")
                    : (StatusCodes.Status400BadRequest, "BadRequest");
        }

        if (error.Code == "Taxonomy.LimitExceeded")
        {
            return (StatusCodes.Status422UnprocessableEntity, "TaxonomyLimitExceeded");
        }

        if (error.Code == "Ticketing.NoTenantContext")
        {
            // Defensa en profundidad (AGENTS §15): la política de sesión de Api lo impide antes.
            return (StatusCodes.Status403Forbidden, "Forbidden");
        }

        // ------------------------------------------------------------------ Spec 006 (T4): incidencias
        //
        // Contrato ENTREGADO por T2 (IncidentErrors, notas de enrutado HTTP): 422 UNIFORME de
        // taxonomía (inexistente ≡ cross-tenant ≡ inactiva, sin oráculo — D6/US-1), 404 UNIFORME
        // de detalle (inexistente ≡ cross-tenant, sin oráculo — US-3), 400 de FORMA (el
        // validador FluentValidation la anticipa; aquí es defensa en profundidad del Domain, con
        // el código genérico "BadRequest" y SIN detail propio — patrón de los VO de 005) y 500 de
        // DEFECTO con código estable (ReferenceConflict tras agotar reintentos y
        // Reference.CounterNegative/CounterOverflow de un contador corrupto: señal de bug que
        // NUNCA debe caer en el 500 genérico sin código).
        if (error.Code == "Incident.InvalidCategory")
        {
            return (StatusCodes.Status422UnprocessableEntity, "InvalidCategory");
        }

        if (error.Code == "Incident.InvalidPriority")
        {
            return (StatusCodes.Status422UnprocessableEntity, "InvalidPriority");
        }

        // ------------------------------------------------------------------ Spec 007 (T4a): ciclo de vida
        //
        // Contrato ENTREGADO por T2 (IncidentErrors, notas de enrutado HTTP): 409 de CONFLICTO DE
        // ESTADO (máquina D5, perdedora de la transición paralela y comentarios en Closed — D8
        // comparten el MISMO código de Domain Incident.InvalidTransition; y ya asignada — D7),
        // 422 de REGLA DE NEGOCIO (assignee fuera del pool extendido y pool round-robin vacío —
        // uniformes, sin oráculo de membresía), 403 de AUTORIZACIÓN (la matriz D2 que aplica
        // Application es la barrera real del gate transition ratificado; la primera barrera de
        // assign/comments es la política de Api con su 403 genérico "Forbidden") y 400 de FORMA
        // (target kebab fuera del catálogo: el validador FluentValidation lo anticipa; aquí es
        // defensa en profundidad CON detail propio). Los errores de forma del VO CommentBody
        // (CommentBody.Empty/TooLong, propagados por Domain) → 400 genérico "BadRequest" SIN
        // detail (patrón de los VO de 005/006: la primera línea es ValidationFailed).
        if (error.Code == "Incident.InvalidTransition")
        {
            return (StatusCodes.Status409Conflict, "InvalidTransition");
        }

        if (error.Code == "Incident.AlreadyAssigned")
        {
            return (StatusCodes.Status409Conflict, "AlreadyAssigned");
        }

        if (error.Code == "Incident.InvalidAssignee")
        {
            return (StatusCodes.Status422UnprocessableEntity, "InvalidAssignee");
        }

        if (error.Code == "Incident.EmptyAgentPool")
        {
            return (StatusCodes.Status422UnprocessableEntity, "EmptyAgentPool");
        }

        if (error.Code == "Incident.TransitionForbidden")
        {
            return (StatusCodes.Status403Forbidden, "TransitionForbidden");
        }

        if (error.Code == "Incident.AssignForbidden")
        {
            return (StatusCodes.Status403Forbidden, "AssignForbidden");
        }

        if (error.Code == "Incident.InternalCommentForbidden")
        {
            return (StatusCodes.Status403Forbidden, "InternalCommentForbidden");
        }

        if (error.Code == "Incident.InvalidTargetStatus")
        {
            return (StatusCodes.Status400BadRequest, "InvalidTargetStatus");
        }

        if (error.Code.StartsWith("CommentBody.", StringComparison.Ordinal))
        {
            // Forma del VO (defensa: FluentValidation la valida antes) — sin detail propio.
            return (StatusCodes.Status400BadRequest, "BadRequest");
        }

        if (error.Code == "Incident.NotFound")
        {
            return (StatusCodes.Status404NotFound, "IncidentNotFound");
        }

        // ------------------------------------------------------------------ Spec 008 (T4): adjuntos
        //
        // Contrato ENTREGADO por T2 (AttachmentErrors, notas de enrutado HTTP documentadas): 413
        // de TAMAÑO (D3: > 10 MB — el mismo código que el guard de forma de Domain; Application lo
        // emite ANTES, desde el stream real; el capado temprano de la Api/T4 responde con el MISMO
        // código), 415 de TIPO (allowlist declarada o magic bytes que no confirman — fail-closed),
        // 422 de FICHERO VACÍO (el agregado exige SizeBytes > 0) y 403 de AUTORIZACIÓN
        // (UploadForbidden — segunda barrera del permiso Incident:Comment, D1; la primera es la
        // política de Api con su 403 genérico "Forbidden"). El 409 de estado (D2: Closed) NO se
        // duplica: el código compartido Incident.InvalidTransition cae en el mapeo de 007 (misma
        // máquina, mismo contrato) y la cuota D6 no es un Error (QuotaExceededException → handler
        // de excepciones → 403 "QuotaExceeded", reuso de 006 sin código nuevo). El 400 de FORMA
        // (Attachment.InvalidContent — precondición de transporte que la Api/T4 siempre cumple — y
        // los VOs AttachmentFileName.*) → código genérico "BadRequest" SIN detail propio (patrón
        // de los VOs de 005/006/007: la primera línea es ValidationFailed).
        if (error.Code.StartsWith("Attachment.", StringComparison.Ordinal))
        {
            return error.Code switch
            {
                "Attachment.TooLarge" => (StatusCodes.Status413PayloadTooLarge, "AttachmentTooLarge"),
                "Attachment.InvalidType" => (StatusCodes.Status415UnsupportedMediaType, "AttachmentInvalidType"),
                "Attachment.InvalidSize" => (StatusCodes.Status422UnprocessableEntity, "AttachmentInvalidSize"),
                "Attachment.UploadForbidden" => (StatusCodes.Status403Forbidden, "UploadForbidden"),
                // Attachment.InvalidContent (defensa de transporte) y cualquier forma de VO:
                // forma del contrato → ValidationFailed (primera línea); sin detail propio.
                _ => (StatusCodes.Status400BadRequest, "BadRequest"),
            };
        }

        if (error.Code.StartsWith("AttachmentFileName.", StringComparison.Ordinal))
        {
            // Forma del VO (defensa: el saneado de Application y el propio VO la validan antes)
            // — sin detail propio.
            return (StatusCodes.Status400BadRequest, "BadRequest");
        }

        if (error.Code == "Incident.ReferenceConflict")
        {
            return (StatusCodes.Status500InternalServerError, "ReferenceConflict");
        }

        if (error.Code.StartsWith("Incident.Invalid", StringComparison.Ordinal))
        {
            // InvalidTitle/InvalidDescription/InvalidReference (códigos de DOMAIN, revalidados por
            // los VOs): el contrato de forma del cliente es ValidationFailed (primera línea).
            return (StatusCodes.Status400BadRequest, "BadRequest");
        }

        if (error.Code.StartsWith("Reference.", StringComparison.Ordinal))
        {
            // Contador corrupto (Reference.CounterNegative/CounterOverflow): 500 con el código
            // corto estable (CounterNegative/CounterOverflow) — señal de bug rastreable.
            return (StatusCodes.Status500InternalServerError, error.Code["Reference.".Length..]);
        }

        // ------------------------------------------------------------------ Spec 009 (T3): notificaciones
        //
        // Contrato ENTREGADO por T1 (NotificationErrors, notas de enrutado HTTP): 404 UNIFORME
        // (inexistente ≡ ajena ≡ cross-tenant — sin oráculo, US-4/US-5), 409 de estado de
        // entrega (canal email o no-Sent: defensa; la marca idempotente "ya leída" es éxito) y
        // 403 de defensa en profundidad (NoTenantContext — la política de sesión lo impide
        // antes). El código corto del 409 es NotificationInvalidTransition para NO colisionar
        // con la clave localizada InvalidTransition de las incidencias (007: texto propio del
        // ciclo de vida del incidente).
        if (error.Code.StartsWith("Notification.", StringComparison.Ordinal))
        {
            return error.Code switch
            {
                "Notification.NotFound" => (StatusCodes.Status404NotFound, "NotificationNotFound"),
                "Notification.InvalidTransition" => (StatusCodes.Status409Conflict, "NotificationInvalidTransition"),
                "Notification.NoTenantContext" => (StatusCodes.Status403Forbidden, "Forbidden"),
                _ => (StatusCodes.Status400BadRequest, "BadRequest"), // forma del VO (defensa: FV la valida antes)
            };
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
            : TicketingTexts.TryGetDetail(code, TicketingTexts.UICultureOf(httpContext), out var ticketingDetail)
                ? ticketingDetail
                : IncidentTexts.TryGetDetail(code, IncidentTexts.UICultureOf(httpContext), out var incidentDetail)
                    ? incidentDetail
                    : AttachmentTexts.TryGetDetail(code, AttachmentTexts.UICultureOf(httpContext), out var attachmentDetail)
                        ? attachmentDetail
                        : NotificationTexts.TryGetDetail(code, NotificationTexts.UICultureOf(httpContext), out var notificationDetail)
                            ? notificationDetail
                            : null;

    /// <summary>Ventana de rate limit en segundos para la cabecera <c>Retry-After</c>.</summary>
    public static TimeSpan RetryAfterFrom(AuthOptions options, int windowMinutes)
        => TimeSpan.FromMinutes(Math.Max(1, windowMinutes));
}
