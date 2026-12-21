using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace Fixedfy.Api.Resources;

/// <summary>
/// Detalles de error de las incidencias de Ticketing en ES/EN (spec 006, §8). Viven en
/// <c>Resources/IncidentTexts.resx</c> (neutral = inglés) y su contraparte
/// <c>.es-ES.resx</c>, accedidos por un <see cref="ResourceManager"/> propio.
/// </summary>
/// <remarks>
/// <para>
/// Mismo patrón que <see cref="TicketingTexts"/> y por la misma razón: el texto se resuelve con
/// la cultura <em>de esta petición</em> (feature de localización), no con
/// <see cref="CultureInfo.CurrentUICulture"/> del hilo, que no es estable dentro del pipeline de
/// errores. El contrato de claves lo vigila <c>IncidentTextsResourceParityTests</c> (Api.Tests).
/// </para>
/// <para>
/// Las claves son las 3 del contrato de 006 §8 (<c>InvalidCategory</c>, <c>InvalidPriority</c>,
/// <c>IncidentNotFound</c>) y las 8 del ciclo de vida de 007 §8 (<c>InvalidTransition</c>,
/// <c>AlreadyAssigned</c>, <c>InvalidAssignee</c>, <c>EmptyAgentPool</c> y las 3 de autorización
/// <c>TransitionForbidden</c>/<c>AssignForbidden</c>/<c>InternalCommentForbidden</c> + la forma
/// defensiva <c>InvalidTargetStatus</c>), enrutadas por <c>TenancyProblemWriter</c>. Los 400 de
/// FORMA (validador FluentValidation → <c>ValidationFailed</c>; defensivo <c>Incident.Invalid*</c>
/// de Domain y <c>CommentBody.*</c> → código genérico <c>BadRequest</c>, patrón de 005) y los 500
/// de defecto (<c>ReferenceConflict</c>/<c>Reference.Counter*</c>) NO llevan <c>detail</c>
/// propio: título genérico de <see cref="ProblemDetailsTexts"/>. La ACCIÓN de auditoría
/// <c>IncidentCreated</c> NO se localiza (§8; patrón de 005).
/// </para>
/// </remarks>
internal static class IncidentTexts
{
    /// <summary>Cultura neutral del contenido (inglés).</summary>
    internal const string NeutralLanguageName = "en";

    /// <summary>Cultura por defecto del producto: español (igual que web y móvil).</summary>
    internal const string DefaultLanguageName = "es-ES";

    /// <summary>Cultura por defecto para los mensajes de error de incidencias.</summary>
    internal static readonly CultureInfo DefaultUICulture = CultureInfo.GetCultureInfo(DefaultLanguageName);

    /// <summary>Únicas culturas servidas: ES y EN (AGENTS.md §8).</summary>
    internal static readonly CultureInfo[] SupportedUICultures =
    [
        DefaultUICulture,
        CultureInfo.GetCultureInfo(NeutralLanguageName),
    ];

    private const string ResourceBaseName = "Fixedfy.Api.Resources.IncidentTexts";

    private static readonly ResourceManager Messages =
        new(ResourceBaseName, typeof(IncidentTexts).Assembly);

    /// <summary>
    /// Devuelve el <c>detail</c> localizado del código corto de incidencias. Un
    /// <see langword="false"/> significa «recurso ausente»: el llamador conserva el comportamiento
    /// de respaldo y nunca deja el campo vacío ni filtra la clave interna.
    /// </summary>
    internal static bool TryGetDetail(string code, CultureInfo culture, out string? detail)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentNullException.ThrowIfNull(culture);

        detail = Messages.GetString(code, culture);
        return detail is not null;
    }

    /// <summary>
    /// Cultura de interfaz de la petición: la resuelta por <c>UseRequestLocalization</c> y, si el
    /// pipeline todavía no la aplicó, la del hilo. Nunca se lee un valor del cuerpo ni de la query.
    /// </summary>
    internal static CultureInfo UICultureOf(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var fromFeature = httpContext.Features
            .Get<IRequestCultureFeature>()?
            .RequestCulture
            .UICulture;

        return fromFeature ?? CultureInfo.CurrentUICulture;
    }
}
