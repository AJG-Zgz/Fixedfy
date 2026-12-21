using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Entidad hija de la raíz <c>Incident</c> (spec 008 §3, D4): adjunto de la incidencia —
/// metadatos del fichero persistido por el puerto <c>IFileStorage</c> (el contenido y la
/// ruta física viven fuera del agregado; Ticketing no conoce proveedores de storage, AGENTS
/// §7). SOLO puede crearse desde la raíz <see cref="Incident"/> (constructor internal —
/// AGENTS §2: las hijas solo vía raíz); no se expone ningún factory público. Sin FK física
/// (integridad lógica, patrón 006/007); la tabla, el índice
/// <c>(OrganizationId, IncidentId, CreatedAt)</c> y el lookup tenant-scoped por
/// <see cref="StorageKey"/> los define Infrastructure en la migración de 008 (T3).
/// </summary>
public sealed class Attachment : Entity<AttachmentId>
{
    /// <summary>Límite por fichero (D3): 10 MB exactos — 10 * 1024 * 1024 bytes.</summary>
    public const long MaxSizeBytes = 10_485_760;

    /// <summary>Clave opaca del proveedor, ya validada en forma (D4: nunca derivada del nombre).</summary>
    public StorageKey StorageKey { get; private set; } = null!;

    /// <summary>Nombre saneado (Application) y revalidado en forma (sin separadores ni control).</summary>
    public AttachmentFileName FileName { get; private set; } = null!;

    /// <summary>Content-type de la allowlist D3 (la verificación de magic bytes es de Application).</summary>
    public StoredContentType ContentType { get; private set; } = null!;

    /// <summary>Tamaño declarado en bytes: &gt; 0 y ≤ <see cref="MaxSizeBytes"/> (10 MB, D3).</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Actor que sube el fichero (Guid opaco; el email se resuelve por join en lectura, D8/§10).</summary>
    public ActorId UploadedBy { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    private Attachment() { } // EF Core

    internal Attachment(StorageKey storageKey, AttachmentFileName fileName, StoredContentType contentType,
        long sizeBytes, ActorId uploadedBy, IDateTimeProvider clock)
        : base(AttachmentId.Create())
    {
        StorageKey = storageKey;
        FileName = fileName;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        UploadedBy = uploadedBy;
        CreatedAt = clock.UtcNow;
    }
}
