using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace Fixedfy.Api.Resources;

/// <summary>
/// Detalles de error de los ADJUNTOS (spec 008, §8) en ES/EN. Viven en
/// <c>Resources/AttachmentTexts.resx</c> (neutral = inglés) y su contraparte <c>.es-ES.resx</c>,
/// accedidos por un <see cref="ResourceManager"/> propio.
/// </summary>
/// <remarks>
/// <para>
/// DECISIÓN (T4): familia PROPIA de recursos en lugar de extender <see cref="IncidentTexts"/> —
/// espeja la familia de errores <c>AttachmentErrors</c> de Application (T2, contexto File
/// transversal) y sigue el patrón un-recurso-por-familia de
/// <see cref="AuthTexts"/>/<see cref="TicketingTexts"/>/<see cref="IncidentTexts"/>. Mismo
/// mecanismo: el texto se resuelve con la cultura <em>de esta petición</em> (feature de
/// localización), no con la del hilo. La paridad la vigila
/// <c>AttachmentTextsResourceParityTests</c> (Api.Tests).
/// </para>
/// <para>
/// Claves: las 4 del contrato de 008 §8 (<c>AttachmentTooLarge</c>, <c>AttachmentInvalidType</c>,
/// <c>AttachmentInvalidSize</c>, <c>UploadForbidden</c>), enrutadas por
/// <c>TenancyProblemWriter</c>. El 400 de FORMA (defensivo <c>Attachment.InvalidContent</c> y los
/// VOs <c>AttachmentFileName.*</c>) NO lleva detail propio (código genérico BadRequest, patrón de
/// 005/006/007). La ACCIÓN de auditoría <c>IncidentAttachmentAdded</c> NO se localiza (§8).
/// </para>
/// </remarks>
internal static class AttachmentTexts
{
    /// <summary>Cultura neutral del contenido (inglés).</summary>
    internal const string NeutralLanguageName = "en";

    /// <summary>Cultura por defecto del producto: español (igual que web y móvil).</summary>
    internal const string DefaultLanguageName = "es-ES";

    /// <summary>Cultura por defecto para los mensajes de error de adjuntos.</summary>
    internal static readonly CultureInfo DefaultUICulture = CultureInfo.GetCultureInfo(DefaultLanguageName);

    /// <summary>Únicas culturas servidas: ES y EN (AGENTS.md §8).</summary>
    internal static readonly CultureInfo[] SupportedUICultures =
    [
        DefaultUICulture,
        CultureInfo.GetCultureInfo(NeutralLanguageName),
    ];

    private const string ResourceBaseName = "Fixedfy.Api.Resources.AttachmentTexts";

    private static readonly ResourceManager Messages =
        new(ResourceBaseName, typeof(AttachmentTexts).Assembly);

    /// <summary>
    /// Devuelve el <c>detail</c> localizado del código corto de adjuntos. Un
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
