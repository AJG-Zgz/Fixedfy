using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace Fixedfy.Api.Resources;

/// <summary>
/// Textos genéricos de error en ES/EN (spec 001 §7; tarea 2.7). Viven en
/// <c>Resources/ProblemDetailsMessages.resx</c> (neutral = inglés) y su contraparte
/// <c>.es-ES.resx</c>, accedidos por un <see cref="ResourceManager"/> propio.
/// </summary>
/// <remarks>
/// <para>
/// Se usa <c>ResourceManager</c> en lugar de <c>IStringLocalizer</c> por una razón concreta:
/// el texto debe resolverse con la cultura <em>de esta petición</em>, leída del feature de
/// localización. <c>ResourceManagerStringLocalizer</c> resuelve contra
/// <see cref="CultureInfo.CurrentUICulture"/> del hilo, algo que no conviene asumir dentro del
/// pipeline de errores (el manejador de excepciones puede reanudar en otro hilo). El contrato de
/// traducción es el mismo y <c>ProblemDetailsResourceParityTests</c> (Api.Tests) lo vigila.
/// </para>
/// <para>
/// Solo hay textos para los códigos convencionales de spec 001 §4 más el 500. Para cualquier otro
/// estado se conserva el título estándar RFC 9110 que ya aporta la plataforma.
/// </para>
/// </remarks>
internal static class ProblemDetailsTexts
{
    /// <summary>Cultura neutral del ensamblado (inglés).</summary>
    internal const string NeutralLanguageName = "en";

    /// <summary>Cultura por defecto del producto: español (igual que web y móvil).</summary>
    internal const string DefaultLanguageName = "es-ES";

    /// <summary>Cultura por defecto para los mensajes de error.</summary>
    internal static readonly CultureInfo DefaultUICulture = CultureInfo.GetCultureInfo(DefaultLanguageName);

    /// <summary>Únicas culturas servidas: ES y EN (AGENTS.md §8). Array para que valga como IList.</summary>
    internal static readonly CultureInfo[] SupportedUICultures =
    [
        DefaultUICulture,
        CultureInfo.GetCultureInfo(NeutralLanguageName),
    ];

    private const string ResourceBaseName = "Fixedfy.Api.Resources.ProblemDetailsMessages";

    private static readonly ResourceManager Messages =
        new(ResourceBaseName, typeof(ProblemDetailsTexts).Assembly);

    /// <summary>Prefijo de claves por código convencional (spec 001 §4 + 500).</summary>
    private static readonly IReadOnlyDictionary<int, string> PrefixByStatus = new Dictionary<int, string>
    {
        [StatusCodes.Status400BadRequest] = "problem.validation",
        [StatusCodes.Status401Unauthorized] = "problem.authentication",
        [StatusCodes.Status403Forbidden] = "problem.forbidden",
        [StatusCodes.Status404NotFound] = "problem.not-found",
        [StatusCodes.Status409Conflict] = "problem.conflict",
        [StatusCodes.Status422UnprocessableEntity] = "problem.domain-rule",
        [StatusCodes.Status500InternalServerError] = "problem.internal",
    };

    /// <summary>
    /// Devuelve los textos genéricos localizados del código. Un <see langword="null"/> en la salida
    /// significa «recurso ausente» y el llamador debe conservar lo que trajera la respuesta, nunca
    /// dejar el campo vacío ni filtrar la clave interna.
    /// </summary>
    internal static bool TryGetLocalized(
        int statusCode,
        CultureInfo culture,
        out string? title,
        out string? detail)
    {
        ArgumentNullException.ThrowIfNull(culture);

        if (!PrefixByStatus.TryGetValue(statusCode, out var prefix))
        {
            title = null;
            detail = null;
            return false;
        }

        title = Value($"{prefix}.title", culture);
        detail = Value($"{prefix}.detail", culture);
        return title is not null || detail is not null;
    }

    /// <summary>
    /// Cultura de interfaz de la petición: la resuelta por <c>UseRequestLocalization</c>
    /// (feature) y, si el pipeline todavía no la aplicó, la del hilo. Nunca se lee un valor del
    /// cuerpo ni de un parámetro de consulta.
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

    private static string? Value(string key, CultureInfo culture) => Messages.GetString(key, culture);
}
