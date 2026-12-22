namespace Fixedfy.Infrastructure.Notifications;

/// <summary>
/// Opciones del job de entrega de email (spec 009, US-3/plan §8). El idioma de las plantillas en
/// T2 se resuelve POR CONFIGURACIÓN: el campo <c>User.PreferredLanguage</c> (default <c>es</c> +
/// PATCH de perfil) llega con T3 y su punto de integración es la resolución de idioma del
/// <c>EmailNotificationDeliveryRunner</c> (ver doc de la clase).
/// </summary>
public sealed class EmailDeliveryOptions
{
    /// <summary>Sección de configuración.</summary>
    public const string SectionName = "Notification:EmailDelivery";

    /// <summary>
    /// Idioma de las plantillas email de la entrega (v1: <c>es</c> | <c>en</c>; valor
    /// desconocido → default <c>es</c>). <b>Punto de integración T3</b>: sustituir por
    /// <c>User.PreferredLanguage</c> del destinatario resuelto en el join (default <c>es</c>).
    /// </summary>
    public string DefaultLanguage { get; set; } = "es";

    /// <summary>Tamaño máximo del lote por tick (1..N; el valor razonable de v1 es pequeño).</summary>
    public int BatchSize { get; set; } = 20;
}
