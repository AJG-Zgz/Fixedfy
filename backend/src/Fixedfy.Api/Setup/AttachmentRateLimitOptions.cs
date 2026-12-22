namespace Fixedfy.Api.Setup;

/// <summary>
/// Rate limit de la subida de adjuntos (spec 017, BE-DO-01): partición por ACTOR (el claim
/// <c>sub</c> del token — jamás un valor del cliente) sobre
/// <c>POST /api/v1/incidents/{id}/attachments</c>. Reutiliza el patrón 003/004
/// (<c>RateLimitGate</c> + <c>IRateLimiter</c>/<c>MemoryRateLimiter</c>, ventana deslizante
/// fail-closed) SIN dependencias nuevas; el exceso responde 429 con cabecera
/// <c>Retry-After</c> y ProblemDetails localizado ES/EN (el MISMO contrato 429 de Identity,
/// código <c>RateLimitExceeded</c> — reuso decidido en 017 frente a un código nuevo
/// <c>Attachment.RateLimited</c>: sin error ni recurso nuevos y misma semántica RFC 9110).
/// </summary>
/// <remarks>
/// <para>
/// <b>Valores por defecto (decisión documentada)</b>: <c>10</c> subidas por actor y minuto
/// (<c>MaxUploadsPerMinute</c>, ventana de 1 minuto). Es un tope por usuario autenticado —
/// bastante generoso para el uso real (subir varios adjuntos de una incidencia de una vez) y
/// suficiente para frenar el consumo en bucle del multipart memorizado (API4:2023; el
/// almacenamiento/uso por tenant ya lo acota la cuota D6). Configurable por despliegue vía la
/// sección <c>AttachmentRateLimit</c> (<c>MaxUploadsPerMinute</c> / <c>WindowMinutes</c>).
/// </para>
/// <para>
/// <b>Decisión sobre un limiter GLOBAL de endpoints de negocio (recomendación, NO implementado
/// en 017)</b>: el rate limit se aplica AQUÍ, en el borde HTTP y ANTES de leer/memorizar el
/// cuerpo multipart (posición óptima anti-DoS). La recomendación registrada es adoptar en una
/// spec futura un limiter HTTP GLOBAL (middleware <c>System.Threading.RateLimiting</c> de
/// ASP.NET Core con partición por usuario para los endpoints de negocio de 005–008 y por IP
/// para los anónimos) en lugar de repetir este control endpoint a endpoint; hacerlo global
/// requiere decidir la política de partición y los despliegues multi-instancia (F-03), por lo
/// que 017 solo cubre la subida — la superficie más cara — y no introduce dependencias nuevas.
/// </para>
/// </remarks>
public sealed class AttachmentRateLimitOptions
{
    public const string SectionName = "AttachmentRateLimit";

    /// <summary>Por defecto (BE-DO-01): 10 subidas/minuto/actor.</summary>
    public int MaxUploadsPerMinute { get; set; } = 10;

    /// <summary>Ventana de la partición en minutos (por defecto 1); alimenta <c>Retry-After</c>.</summary>
    public int WindowMinutes { get; set; } = 1;

    /// <summary>Ventana como <see cref="TimeSpan"/> (mínimo 1 minuto, patrón <c>RetryAfterFrom</c>).</summary>
    public TimeSpan Window => TimeSpan.FromMinutes(Math.Max(1, WindowMinutes));
}
