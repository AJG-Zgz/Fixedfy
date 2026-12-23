using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace Fixedfy.Api.Resources;

/// <summary>
/// Detalles de error de las NOTIFICACIONES en ES/EN (spec 009, §4/US-4; tarea T3). Viven en
/// <c>Resources/NotificationTexts.resx</c> (neutral = inglés) y su contraparte
/// <c>.es-ES.resx</c>, accedidos por un <see cref="ResourceManager"/> propio.
/// </summary>
/// <remarks>
/// <para>
/// Mismo patrón que <see cref="IncidentTexts"/> y por la misma razón: el texto se resuelve con
/// la cultura <em>de esta petición</em> (feature de localización), no con
/// <see cref="CultureInfo.CurrentUICulture"/> del hilo, que no es estable dentro del pipeline de
/// errores. El contrato de claves lo vigila <c>NotificationTextsResourceParityTests</c> (Api.Tests).
/// </para>
/// <para>
/// Las claves son las 2 del contrato de 009 (códigos cortos enrutados por
/// <c>TenancyProblemWriter</c>): <c>NotificationNotFound</c> (404 UNIFORME — inexistente ≡ ajena
/// ≡ cross-tenant, sin oráculo, US-4/US-5) y <c>NotificationInvalidTransition</c> (409 de estado
/// de entrega — defensa: el feed solo sirve in-app/Sent; el código corto es PROPIO para no
/// colisionar con la clave <c>InvalidTransition</c> de 007). El 403 usa <c>Forbidden</c> (ya
/// localizado por la familia tenancy) y los 400 de forma NO llevan <c>detail</c> propio (código
/// genérico <c>BadRequest</c>, patrón de 005/006/007).
/// </para>
/// </remarks>
internal static class NotificationTexts
{
    /// <summary>Cultura neutral del contenido (inglés).</summary>
    internal const string NeutralLanguageName = "en";

    /// <summary>Cultura por defecto del producto: español (igual que web y móvil).</summary>
    internal const string DefaultLanguageName = "es-ES";

    /// <summary>Cultura por defecto para los mensajes de error de notificaciones.</summary>
    internal static readonly CultureInfo DefaultUICulture = CultureInfo.GetCultureInfo(DefaultLanguageName);

    /// <summary>Únicas culturas servidas: ES y EN (AGENTS.md §8).</summary>
    internal static readonly CultureInfo[] SupportedUICultures =
    [
        DefaultUICulture,
        CultureInfo.GetCultureInfo(NeutralLanguageName),
    ];

    private const string ResourceBaseName = "Fixedfy.Api.Resources.NotificationTexts";

    private static readonly ResourceManager Messages =
        new(ResourceBaseName, typeof(NotificationTexts).Assembly);

    /// <summary>
    /// Devuelve el <c>detail</c> localizado del código corto de notificaciones. Un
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
