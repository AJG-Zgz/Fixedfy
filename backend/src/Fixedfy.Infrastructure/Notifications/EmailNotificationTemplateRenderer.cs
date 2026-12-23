using System.Collections.ObjectModel;
using System.Reflection;
using System.Text;
using Fixedfy.Domain.Notification.ValueObjects;

namespace Fixedfy.Infrastructure.Notifications;

/// <summary>
/// Renderer de las plantillas email i18n de notificaciones (spec 009 §7, AGENTS §7):
/// <c>Templates/{es,en}/&lt;tipo&gt;.txt</c> — primera línea = ASUNTO, resto = cuerpo — con el
/// placeholder <c>{reference}</c> (dato sin PII por diseño: la reference es texto público
/// interno <c>INC-NNNNNN</c>). Carga EMBEBIDA (EmbeddedResource): las plantillas viajan dentro
/// del ensamblado — sin rutas de fichero en despliegue y sin lectura del disco de la API.
/// </summary>
/// <remarks>
/// <para>
/// <b>Catálogo cerrado</b>: una plantilla por (tipo de notificación, idioma). En v1 SOLO el canal
/// email de <see cref="NotificationType.IncidentAssigned"/> existe (D2: Assigned → in-app +
/// email; los demás tipos son in-app) — un tipo sin plantilla es un error de configuración del
/// contexto y falla explícito (nunca un envío vacío/mal renderizado).
/// </para>
/// <para>
/// <b>Idiomas</b>: allowlist <c>es</c>/<c>en</c> (AGENTS §8: ES+EN obligatorios; CI falla si
/// falta traducción — las dos plantillas embebidas siempre existen). Cualquier otro valor
/// (p. ej. una config errónea) pliega al DEFAULT <c>es</c> — nunca fallo de entrega por i18n.
/// </para>
/// <para>
/// <b>Integración T3</b>: hoy el idioma lo fija la configuración
/// (<c>Notification:EmailDelivery:DefaultLanguage</c>, default <c>es</c>). Cuando T3 añada
/// <c>User.PreferredLanguage</c> (default <c>es</c>) + PATCH de perfil, el
/// <c>EmailNotificationDeliveryRunner</c> pasará el idioma del DESTINATARIO resuelto en el join;
/// el renderer no cambia.
/// </para>
/// </remarks>
public sealed class EmailNotificationTemplateRenderer
{
    /// <summary>Raíz de los recursos embebidos (namespace + carpeta).</summary>
    private const string ResourceRoot = "Fixedfy.Infrastructure.Templates.";

    /// <summary>Placeholder único de las plantillas v1 (dato sin PII).</summary>
    public const string ReferencePlaceholder = "{reference}";

    /// <summary>Idioma por defecto (AGENTS §8: ES+EN, default ES).</summary>
    public const string DefaultLanguage = "es";

    private const string Es = "es";
    private const string En = "en";

    /// <summary>Placeholder del resourceId por tipo de notificación (v1: solo el email de Assigned).</summary>
    private static readonly IReadOnlyDictionary<NotificationType, string> TemplateFiles =
        new ReadOnlyDictionary<NotificationType, string>(
            new Dictionary<NotificationType, string>
            {
                [NotificationType.IncidentAssigned] = "notification-assigned.txt",
            });

    private static readonly HashSet<string> AllowedLanguages = new(StringComparer.OrdinalIgnoreCase) { Es, En };

    /// <summary>
    /// Renderiza (asunto, cuerpo) para el tipo y el idioma pedidos, con la reference sustituida.
    /// Falla explícito si el tipo no tiene plantilla de email (error de configuración del canal).
    /// </summary>
    public (string Subject, string Body) Render(NotificationType type, string language, string reference)
    {
        if (!TemplateFiles.TryGetValue(type, out var fileName))
        {
            throw new InvalidOperationException(
                $"No existe plantilla de email para el tipo de notificación '{type}' " +
                "(v1: solo IncidentAssigned viaja por email — política D2 de la spec 009).");
        }

        var normalizedLanguage = NormalizeLanguage(language);
        var resourcePath = $"{ResourceRoot}{normalizedLanguage}.{fileName}";

        var content = ReadResource(resourcePath)
            ?? throw new InvalidOperationException(
                $"La plantilla de email '{resourcePath}' no está embebida en el ensamblado " +
                "(revisar el ItemGroup EmbeddedResource de Fixedfy.Infrastructure.csproj).");

        // Primera línea = asunto; el resto (incluidas líneas vacías intermedias) = cuerpo.
        var separator = content.IndexOf('\n');
        var subject = separator < 0 ? content : content[..separator];
        var body = separator < 0 ? string.Empty : content[(separator + 1)..];

        return (
            FillPlaceholder(subject.TrimEnd('\r'), reference),
            FillPlaceholder(body.TrimEnd(), reference));
    }

    private static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return DefaultLanguage;
        }

        var trimmed = language.Trim().ToLowerInvariant();
        return AllowedLanguages.Contains(trimmed) ? trimmed : DefaultLanguage;
    }

    private static string? ReadResource(string resourcePath)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourcePath);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string FillPlaceholder(string text, string reference) =>
        text.Replace(ReferencePlaceholder, reference, StringComparison.Ordinal);
}
