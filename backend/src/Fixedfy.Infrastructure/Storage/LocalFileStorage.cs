using Fixedfy.Application.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Storage;

/// <summary>
/// Implementación local de <see cref="IFileStorage"/> (configuración <c>Storage:Provider=Local</c>).
/// Expone claves lógicas opacas; jamás rutas físicas del servidor (AGENTS.md §7, OWASP A01/A03).
/// </summary>
public sealed class LocalFileStorage : IFileStorage
{
    private const int BufferSize = 81920;

    // BE-STOR-01 (spec 017): el mapa cubre la allowlist D3 COMPLETA
    // (StoredContentType.AllowedValues — la lista la fija Domain.Ticketing y Application la
    // re-verifica por magic bytes): antes los adjuntos docx/xlsx/csv nacían como «.bin». La
    // extensión es SOLO cosmética del proveedor local (la clave sigue siendo opaca y la
    // descarga usa el Content-Type canónico persistido, jamás la extensión).
    private static readonly IReadOnlyDictionary<string, string> SafeExtensions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/png"] = ".png",
            ["image/jpeg"] = ".jpg",
            ["image/webp"] = ".webp",
            ["image/gif"] = ".gif",
            ["application/pdf"] = ".pdf",
            ["text/plain"] = ".txt",
            ["text/csv"] = ".csv",
            ["application/zip"] = ".zip",
            ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
            ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        };

    private readonly string _root;
    private readonly long _maxFileSizeBytes;
    private readonly ILogger<LocalFileStorage> _logger;

    public LocalFileStorage(IOptions<LocalFileStorageOptions> options, ILogger<LocalFileStorage> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var configured = options.Value;
        if (configured.MaxFileSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Storage:Local:MaxFileSizeBytes debe ser positivo.");
        }

        _root = ResolveRoot(configured.RootPath);
        _maxFileSizeBytes = configured.MaxFileSizeBytes;
    }

    /// <inheritdoc />
    public async Task<string> SaveAsync(Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (!content.CanRead)
        {
            throw new ArgumentException("El flujo de contenido no es legible.", nameof(content));
        }

        var key = BuildKey(contentType);
        var destination = ResolveRequired(key);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        try
        {
            await using var target = new FileStream(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous);

            await CopyWithLimitAsync(content, target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // No dejar objetos hueros si la escritura falla a mitad (integra + PII potencial).
            TryDeleteUnreferenced(destination);
            throw;
        }

        return key;
    }

    /// <inheritdoc />
    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);
        EnsureValidKey(storageKey);
        cancellationToken.ThrowIfCancellationRequested();

        var source = ResolveOptional(storageKey);
        if (source is null || !File.Exists(source))
        {
            return Task.FromResult<Stream?>(null);
        }

        try
        {
            Stream opened = new FileStream(
                source,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            return Task.FromResult<Stream?>(opened);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                ex,
                "No se pudo abrir el objeto almacenado ({StorageKeyLength} caracteres).",
                storageKey.Length);
            return Task.FromResult<Stream?>(null);
        }
    }

    /// <inheritdoc />
    public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        // Escritura no destructiva sobre una sonda propia: no lee ni altera objetos de usuario.
        var probe = Path.Combine(_root, LocalFileStorageOptions.ReadinessProbeFileName);

        try
        {
            Directory.CreateDirectory(_root);
            using var handle = new FileStream(
                probe,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.WriteThrough);

            handle.WriteByte(0);
            handle.Flush(flushToDisk: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "El almacenamiento local no está operativo.");
            return Task.FromResult(false);
        }

        TryDeleteUnreferenced(probe);
        return Task.FromResult(true);
    }

    private async Task CopyWithLimitAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var written = 0L;

        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            written += read;
            if (written > _maxFileSizeBytes)
            {
                throw new IOException($"El contenido supera el límite configurado de {_maxFileSizeBytes} bytes.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static string BuildKey(string contentType)
    {
        var extension = contentType is not null && SafeExtensions.TryGetValue(contentType, out var mapped)
            ? mapped
            : ".bin";

        return $"{Guid.NewGuid():N}{extension}";
    }

    private static string ResolveRoot(string configuredRoot)
    {
        if (string.IsNullOrWhiteSpace(configuredRoot))
        {
            configuredRoot = LocalFileStorageOptions.DefaultRootPath;
        }

        var root = Path.IsPathRooted(configuredRoot)
            ? configuredRoot
            : Path.Combine(AppContext.BaseDirectory, configuredRoot);

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    /// <summary>
    /// Resuelve una clave frente a la raíz y rechaza traversal (../../), rutas absolutas y
    /// escapes del directorio de almacenamiento.
    /// </summary>
    private string ResolveRequired(string storageKey)
    {
        var resolved = ResolveOptional(storageKey)
            ?? throw new ArgumentException("La clave de almacenamiento es inválida.", nameof(storageKey));

        return resolved;
    }

    /// <summary>
    /// Rechaza explícitamente claves malformadas (traversal <c>..</c>, rutas absolutas, cualquier
    /// separador de directorio): son entrada inválida (400/422), no "objeto inexistente" (404). Las
    /// claves válidas pero ausentes siguen devolviendo <c>null</c> desde <see cref="OpenReadAsync"/>.
    /// </summary>
    private static void EnsureValidKey(string storageKey)
    {
        if (Path.IsPathRooted(storageKey)
            || storageKey.Contains("..", StringComparison.Ordinal)
            || storageKey.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, Path.VolumeSeparatorChar]) >= 0)
        {
            throw new ArgumentException("La clave de almacenamiento es inválida.", nameof(storageKey));
        }
    }

    private string? ResolveOptional(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey)
            || Path.IsPathRooted(storageKey)
            || storageKey.Contains("..", StringComparison.Ordinal)
            || storageKey.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, Path.VolumeSeparatorChar]) >= 0)
        {
            return null;
        }

        var candidate = Path.GetFullPath(Path.Combine(_root, storageKey));
        var rootPrefix = _root + Path.DirectorySeparatorChar;

        return candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
            ? candidate
            : null;
    }

    private void TryDeleteUnreferenced(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "No se pudo limpiar un objeto temporal de almacenamiento.");
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogDebug(ex, "No se pudo limpiar un objeto temporal de almacenamiento.");
        }
    }
}
