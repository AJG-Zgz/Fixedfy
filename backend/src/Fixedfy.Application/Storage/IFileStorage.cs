namespace Fixedfy.Application.Storage;

/// <summary>
/// Puerto de almacenamiento de ficheros (AGENTS.md §7). Vive en Application por DIP: los casos de
/// uso declaran el contrato y <c>Infrastructure</c> lo implementa (Local, S3, Azure Blob).
/// </summary>
/// <remarks>
/// Devuelve siempre una clave de almacenamiento opaca, nunca una ruta física del servidor.
/// Spec 001 solo necesita readiness sobre el proveedor configurado; validación de MIME, cuotas de
/// almacenamiento, antivirus hook y el VO <c>StorageKey</c> corresponden al contexto File (spec 008).
/// </remarks>
public interface IFileStorage
{
    /// <summary>
    /// Persiste el contenido y devuelve su clave de almacenamiento.
    /// </summary>
    /// <param name="content">Flujo de entrada; se copia íntegramente antes de devolver.</param>
    /// <param name="contentType">MIME declarado por el llamador. En 001 no se valida: solo se usa,
    /// de forma segura, para sugerir la extensión del objeto.</param>
    Task<string> SaveAsync(Stream content, string contentType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Abre el objeto almacenado para lectura. Devuelve <see langword="null"/> si la clave no existe.
    /// </summary>
    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Comprueba que el proveedor está operativo sin tocar datos de usuario: escritura de una sonda
    /// temporal propia que se elimina (no destructiva).
    /// </summary>
    Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default);
}
