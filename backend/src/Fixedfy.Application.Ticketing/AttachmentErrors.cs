using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Ticketing;

/// <summary>
/// Códigos de error del contexto Ticketing para ADJUNTOS (spec 008). Los usa la API (T4) para
/// mapear <c>Result</c> fallidos a <c>ProblemDetails</c> con la extensión <c>code</c>.
/// DECISIÓN (ratificada en la tarea): familia PROPIA <c>AttachmentErrors</c> en lugar de
/// extender <see cref="IncidentErrors"/> — la spec 008 declara los códigos como
/// <c>Attachment.*</c> (§8 i18n: <c>Attachment.TooLarge</c>/<c>Attachment.InvalidType</c>) y el
/// puerto de storage/cuota es transversal al contexto File; mantenerlos agrupados evita inflar
/// la familia de incidencias. La excepción es el 409 de D2, que conserva el código compartido
/// <c>Incident.InvalidTransition</c> (misma máquina de estados, T4 lo mapea a 409 por código).
/// </summary>
/// <remarks>
/// <para>
/// Notas de enrutado HTTP para T4 (contrato spec §5):
/// <list type="bullet">
/// <item><see cref="TooLarge"/> → <c>413</c> (D3: &gt; 10 MB — el mismo código que el guard de
/// forma de Domain; Application lo emite ANTES, desde el stream real).</item>
/// <item><see cref="InvalidType"/> → <c>415</c> (D3: content-type declarado fuera de la
/// allowlist O magic bytes que no la confirman — fail-closed).</item>
/// <item><see cref="InvalidSize"/> → <c>422</c> (fichero VACÍO de 0 bytes: el invariante del
/// agregado exige <c>SizeBytes &gt; 0</c>; el mismo código <c>Attachment.InvalidSize</c> de
/// Domain).</item>
/// <item><see cref="InvalidContent"/> → <c>400</c> (defensa en profundidad: el transporte no
/// respetó el contrato de handler — stream ausente o no posicionable; jamás es un caso de
/// negocio, la Api/T4 SIEMPRE entrega un stream memorizado y posicionable).</item>
/// <item><see cref="UploadForbidden"/> → <c>403</c> (segunda barrera del permiso
/// <c>Incident:Comment</c>, D1; la primera es la política de Api).</item>
/// <item><see cref="ClosedIncident"/> → <c>409</c> por su código <c>Incident.InvalidTransition</c>
/// (D2: adjuntar bloqueado en <c>Closed</c>, consistente con 007 — historial congelado).</item>
/// <item>La denegación de cuota de storage (D6) NO es un <c>Error</c>: el handler lanza
/// <c>QuotaExceededException</c> y el mapeo EXISTENTE de Api responde <c>403</c> con
/// <c>code: QuotaExceeded</c> (reuso, sin código nuevo).</item>
/// <item>La descarga NO tiene códigos propios: inexistente ≡ cross-tenant ≡ sin
/// <c>Incident:View</c> devuelven el MISMO <see cref="IncidentErrors.NotFound"/> (404 uniforme,
/// sin oráculo, US-2).</item>
/// </list>
/// </para>
/// </remarks>
public static class AttachmentErrors
{
    /// <summary>US-1/D3: 413 — el contenido real del stream supera el límite de 10 MB por fichero (<see cref="Domain.Ticketing.Attachment.MaxSizeBytes"/>).</summary>
    public static readonly Error TooLarge =
        new("Attachment.TooLarge", $"Attachment size cannot exceed {Domain.Ticketing.Attachment.MaxSizeBytes} bytes");

    /// <summary>US-1/D3: 415 — content-type declarado fuera de la allowlist, o magic bytes que no la confirman (fail-closed).</summary>
    public static readonly Error InvalidType =
        new("Attachment.InvalidType", "Attachment content does not match an allowed type (allowlist D3)");

    /// <summary>US-1: 422 — fichero vacío (0 bytes): el agregado exige un tamaño &gt; 0 (mismo código que el guard de forma de Domain).</summary>
    public static readonly Error InvalidSize =
        new("Attachment.InvalidSize", "Attachment size must be greater than zero");

    /// <summary>
    /// Defensa en profundidad: el transporte violó el contrato del comando (stream ausente o no
    /// posicionable). La Api (T4) memoriza la sección multipart ANTES de invocar el handler, de
    /// modo que este error solo es alcanzable por un defecto o un uso directo del caso de uso.
    /// </summary>
    public static readonly Error InvalidContent =
        new("Attachment.InvalidContent", "Attachment content stream must be provided and seekable");

    /// <summary>US-1/D1: 403 — el actor carece del permiso <c>Incident:Comment</c> (segunda barrera; la primera es la política de Api).</summary>
    public static readonly Error UploadForbidden =
        new("Attachment.UploadForbidden", "The actor is not allowed to attach files to incidents");

    /// <summary>
    /// US-1/D2: 409 — la incidencia está <c>Closed</c>: adjuntar está bloqueado (historial
    /// congelado, consistente con 007). El CÓDIGO es el compartido <c>Incident.InvalidTransition</c>
    /// (el guard de <c>Incident.AddAttachment</c> produce el mismo código); Application lo emite
    /// EXPLÍCITAMENTE ANTES de la cuota y de la validación de contenido para que el orden de la
    /// spec (409 → cuota → 413/415) sea determinista sin leer el stream.
    /// </summary>
    public static readonly Error ClosedIncident =
        new("Incident.InvalidTransition", "Attachments are not allowed on a closed incident");
}
