using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace Fixedfy.Api.Resources;

/// <summary>
/// Mensajes de usuario de los endpoints de autenticación en ES/EN (spec 002, tarea 3.3). Viven en
/// <c>Resources/AuthTexts.resx</c> (neutral = inglés) y su contraparte <c>.es-ES.resx</c>.
/// </summary>
/// <remarks>
/// <para>
/// Mismo patrón que <see cref="ProblemDetailsTexts"/> y por la misma razón: el texto se resuelve
/// con la cultura <em>de esta petición</em> (feature de localización), no con
/// <see cref="CultureInfo.CurrentUICulture"/> del hilo, que no es estable dentro del pipeline de
/// errores. El contrato de claves lo vigila <c>AuthTextsResourceParityTests</c> (Api.Tests).
/// </para>
/// <para>
/// Las claves son los códigos cortos estables de <c>Fixedfy.Application.Identity.AuthErrors</c>
/// (sin el prefijo <c>Auth.</c>). El título genérico del ProblemDetails sigue saliendo de
/// <see cref="ProblemDetailsTexts"/> por código HTTP; aquí solo vive el <c>detail</c> específico de
/// autenticación.
/// </para>
/// </remarks>
internal static class AuthTexts
{
    /// <summary>Cultura neutral del contenido (inglés).</summary>
    internal const string NeutralLanguageName = "en";

    /// <summary>Cultura por defecto del producto: español (igual que web y móvil).</summary>
    internal const string DefaultLanguageName = "es-ES";

    /// <summary>Cultura por defecto para los mensajes de autenticación.</summary>
    internal static readonly CultureInfo DefaultUICulture = CultureInfo.GetCultureInfo(DefaultLanguageName);

    /// <summary>Únicas culturas servidas: ES y EN (AGENTS.md §8).</summary>
    internal static readonly CultureInfo[] SupportedUICultures =
    [
        DefaultUICulture,
        CultureInfo.GetCultureInfo(NeutralLanguageName),
    ];

    private const string ResourceBaseName = "Fixedfy.Api.Resources.AuthTexts";

    private static readonly ResourceManager Messages =
        new(ResourceBaseName, typeof(AuthTexts).Assembly);

    /// <summary>
    /// Devuelve el <c>detail</c> localizado del código corto de autenticación. Un
    /// <see langword="false"/> significa «recurso ausente»: el llamador decide el texto de respaldo
    /// y nunca deja el campo vacío ni filtra la clave interna.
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
