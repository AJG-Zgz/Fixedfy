namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Lectura de METADATOS de adjuntos por clave de storage (spec 008, D5, ENMIENDA 1):
/// <b>lectura ALTERNATIVA que el flujo vivo ya NO consume</b>. Tras la Enmienda 1 (2026-12-21)
/// la descarga es <c>GET /api/v1/incidents/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c>
/// y el lookup canónico es incidente → hijas por id (patrón de
/// <c>GetIncidentQuery</c> con <c>IIncidentRepository.GetAsync</c>, que trae la raíz con sus
/// hijas). Este puerto queda para casos FUTUROS de acceso directo por clave
/// (<c>UX_Attachments_OrganizationId_StorageKey</c>, T3) — p. ej. diagnósticos o un flujo de
/// retención v1.1 — y conserva su implementación y sus tests (contrato de doble barrera ya
/// verificado en Infrastructure). Puerto PROPIO del contexto Ticketing (no referencia a
/// Infrastructure: AGENTS §2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §3/§15)</b>: la búsqueda exige <paramref name="organizationId"/>;
/// una clave de OTRO tenant es indistinguible de una inexistente (ambas devuelven
/// <see langword="null"/>) — 404 uniforme sin oráculo (US-2/D5). El filtro global EF es la
/// primera barrera; el parámetro, la segunda.
/// </para>
/// <para>
/// <b>Reparto de responsabilidades</b>: este puerto devuelve SOLO metadatos validados
/// (<see cref="AttachmentDownload"/>); el CONTENIDO lo abre la Api (T4) con
/// <c>IFileStorage.OpenReadAsync(key)</c> — la capa de casos de uso jamás transporta streams de
/// descarga. La clave es opaca del proveedor y NO es un dato autorizado por sí sola: cualquiera
/// que la consuma DEBE resolver primero el permiso <c>Incident:View</c> del caller sobre la
/// incidencia propietaria (la query de descarga canónica lo hace ANTES de devolver los
/// metadatos). Sin permiso, el resultado es el MISMO 404 (inexistente ≡ ajeno ≡ sin permiso —
/// sin oráculo).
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
    /// ⇒ el llamador responde 404 sin tocar este puerto).
    /// </summary>
    /// <param name="organizationId">Organización del contexto autenticado (acota TODOS los joins).</param>
    /// <param name="storageKey">Clave opaca (jamás derivada del nombre del fichero, D4).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>
    /// Los metadatos del adjunto, o <see langword="null"/> si la clave no existe en ESA
    /// organización (inexistente ≡ cross-tenant — sin oráculo).
    /// </returns>
    Task<AttachmentDownload?> FindAsync(Guid organizationId, string storageKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Metadatos del adjunto localizado (spec 008, D5/US-2 + ENMIENDA 1). El <see cref="FileName"/>
/// llega ya saneado (persistido saneado en la subida, D8); el <see cref="ContentType"/> es un
/// valor de la allowlist D3. El incidente propietario viaja para que el consumidor resuelva el
/// permiso <c>Incident:View</c> y para las cabeceras <c>Content-Disposition</c> de la Api (T4).
/// </summary>
/// <param name="AttachmentId">Id de la entidad hija (identidad pública del recurso, Enmienda 1).</param>
/// <param name="IncidentId">Incidencia propietaria (por ella se autoriza el acceso, D5).</param>
/// <param name="FileName">Nombre saneado ≤255 (tal como se persistió en la subida, D8).</param>
/// <param name="ContentType">Content-type canónico de la allowlist D3 (cabecera Content-Type de la descarga).</param>
/// <param name="SizeBytes">Tamaño declarado en la subida (≤ 10 MB) — útil para Content-Length.</param>
/// <param name="StorageKey">
/// Clave opaca del proveedor — <b>DATO INTERNO de la Api (D4 + Enmienda 1)</b>: la necesita el
/// endpoint para <c>IFileStorage.OpenReadAsync</c> tras el lookup autorizado y JAMÁS se
/// serializa ni viaja en ninguna cabecera o Location (el cliente solo conoce el
/// <c>attachmentId</c>).
/// </param>
public sealed record AttachmentDownload(
    Guid AttachmentId,
    Guid IncidentId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string StorageKey);
