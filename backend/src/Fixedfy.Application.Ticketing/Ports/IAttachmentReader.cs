namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Lectura de METADATOS de adjuntos por clave de storage (spec 008, D5): lookup
/// attachment→incidente TENANT-SCOPED para el endpoint <c>GET /api/v1/attachments/{key}</c>.
/// Puerto PROPIO del contexto Ticketing (no referencia a Infrastructure: AGENTS §2); la
/// implementación vive en Infrastructure (T3, tarea <c>AddAttachments</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §3/§15)</b>: la búsqueda exige <paramref name="organizationId"/>;
/// una clave de OTRO tenant es indistinguible de una inexistente (ambas devuelven
/// <see langword="null"/>) — 404 uniforme sin oráculo (US-2/D5). El filtro global EF es la
/// primera barrera; el parámetro, la segunda.
/// </para>
/// <para>
/// <b>Reparto de responsabilidades (decisión ratificada en T2)</b>: este puerto devuelve SOLO
/// metadatos validados (<see cref="AttachmentDownload"/>); el CONTENIDO lo abre la Api (T4) con
/// <c>IFileStorage.OpenReadAsync(key)</c> — la capa de casos de uso jamás transporta streams de
/// descarga. La clave es opaca del proveedor y NO es un dato autorizado por sí sola: la
/// autorización (<c>Incident:View</c> del caller sobre la incidencia propietaria, por BD por
/// petición) la aplica el handler de la query ANTES de devolver los metadatos; sin permiso, el
/// resultado es el MISMO 404 (inexistente ≡ ajeno ≡ sin permiso — sin oráculo). La Api jamás
/// recibe una clave que no haya pasado por ese lookup tenant-scoped + permiso.
/// </para>
/// <para>
/// <b>Sin auditoría</b>: las lecturas no se auditan (§9/§10, patrón de 005/007) — la consulta
/// de descarga es una Query; las cabeceras seguras de la respuesta (D5) son de la Api.
/// </para>
/// </remarks>
public interface IAttachmentReader
{
    /// <summary>
    /// Localiza el adjunto del tenant por su clave opaca de storage (D5). Sin promesa de forma:
    /// la clave la genera el proveedor y Application la valida antes de llamar (forma inválida
    /// ⇒ el handler responde 404 sin tocar este puerto).
    /// </summary>
    /// <param name="organizationId">Organización del contexto autenticado (acota TODOS los joins).</param>
    /// <param name="storageKey">Clave opaca de la ruta (jamás derivada del nombre del fichero, D4).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>
    /// Los metadatos del adjunto, o <see langword="null"/> si la clave no existe en ESA
    /// organización (inexistente ≡ cross-tenant — sin oráculo).
    /// </returns>
    Task<AttachmentDownload?> FindAsync(Guid organizationId, string storageKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Metadatos del adjunto localizado (spec 008, D5/US-2). El <see cref="FileName"/> llega ya
/// saneado (persistido saneado en la subida, D8); el <see cref="ContentType"/> es un valor de
/// la allowlist D3. El incidente propietario viaja para que el handler resuelva el permiso
/// <c>Incident:View</c> y para las cabeceras <c>Content-Disposition</c> de la Api (T4).
/// </summary>
/// <param name="AttachmentId">Id de la entidad hija (para <c>Location</c> y trazas de Api).</param>
/// <param name="IncidentId">Incidencia propietaria (por ella se autoriza el acceso, D5).</param>
/// <param name="FileName">Nombre saneado ≤255 (tal como se persistió en la subida, D8).</param>
/// <param name="ContentType">Content-type canónico de la allowlist D3 (cabecera Content-Type de la descarga).</param>
/// <param name="SizeBytes">Tamaño declarado en la subida (≤ 10 MB) — útil para Content-Length.</param>
public sealed record AttachmentDownload(
    Guid AttachmentId,
    Guid IncidentId,
    string FileName,
    string ContentType,
    long SizeBytes);
