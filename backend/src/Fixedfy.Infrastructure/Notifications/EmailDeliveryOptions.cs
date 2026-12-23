namespace Fixedfy.Infrastructure.Notifications;

/// <summary>
/// Opciones del job de entrega de email (spec 009, US-3/plan §8). Con la integración de T3 el
/// idioma de la plantilla es el <c>User.PreferredLanguage</c> del destinatario (default
/// <c>es</c>, D5); esta configuración queda como SOLO-fallback ante un dato vacío del perfil.
/// </summary>
public sealed class EmailDeliveryOptions
{
    /// <summary>Sección de configuración.</summary>
    public const string SectionName = "Notification:EmailDelivery";

    /// <summary>
    /// Fallback del idioma de las plantillas email cuando el destinatario llega SIN
    /// <c>PreferredLanguage</c> (dato antiguo/vacío). La allowlist es/en la aplica el renderer
    /// (valor desconocido → default <c>es</c>).
    /// </summary>
    public string DefaultLanguage { get; set; } = "es";

    /// <summary>Tamaño máximo del lote por tick (1..N; el valor razonable de v1 es pequeño).</summary>
    public int BatchSize { get; set; } = 20;
}
