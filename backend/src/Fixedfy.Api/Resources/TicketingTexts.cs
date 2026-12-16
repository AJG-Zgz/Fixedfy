using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace Fixedfy.Api.Resources;

/// <summary>
/// Detalles de error del contexto Ticketing en ES/EN (spec 005, §7). Viven en
/// <c>Resources/TicketingTexts.resx</c> (neutral = inglés) y su contraparte
/// <c>.es-ES.resx</c>, accedidos por un <see cref="ResourceManager"/> propio.
/// </summary>
/// <remarks>
/// <para>
/// Mismo patrón que <see cref="AuthTexts"/> y <see cref="ProblemDetailsTexts"/> y por la misma
/// razón: el texto se resuelve con la cultura <em>de esta petición</em> (feature de
/// localización), no con <see cref="CultureInfo.CurrentUICulture"/> del hilo, que no es estable
/// dentro del pipeline de errores. El contrato de claves lo vigila
/// <c>TicketingTextsResourceParityTests</c> (Api.Tests).
/// </para>
/// <para>
/// Las claves son los códigos cortos del contrato de 005 (<c>CategoryDuplicateName</c>,
/// <c>PriorityDuplicateName</c>, <c>TaxonomyLimitExceeded</c>, <c>CategoryNotFound</c>,
/// <c>PriorityNotFound</c>) enrutados por <c>TenancyProblemWriter</c>. El título genérico del
/// ProblemDetails sigue saliendo de <see cref="ProblemDetailsTexts"/> por código HTTP; aquí solo
/// vive el <c>detail</c> específico de taxonomía. Las ACCIONES de auditoría
/// (<c>TaxonomySeeded</c>, <c>CategoryCreated</c>, …) NO se localizan (§7).
/// </para>
/// </remarks>
internal static class TicketingTexts
{
    /// <summary>Cultura neutral del contenido (inglés).</summary>
    internal const string NeutralLanguageName = "en";

    /// <summary>Cultura por defecto del producto: español (igual que web y móvil).</summary>
    internal const string DefaultLanguageName = "es-ES";

    /// <summary>Cultura por defecto para los mensajes de error de taxonomía.</summary>
    internal static readonly CultureInfo DefaultUICulture = CultureInfo.GetCultureInfo(DefaultLanguageName);

    /// <summary>Únicas culturas servidas: ES y EN (AGENTS.md §8).</summary>
    internal static readonly CultureInfo[] SupportedUICultures =
    [
        DefaultUICulture,
        CultureInfo.GetCultureInfo(NeutralLanguageName),
    ];

    private const string ResourceBaseName = "Fixedfy.Api.Resources.TicketingTexts";

    private static readonly ResourceManager Messages =
        new(ResourceBaseName, typeof(TicketingTexts).Assembly);

    /// <summary>
    /// Devuelve el <c>detail</c> localizado del código corto de taxonomía. Un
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
