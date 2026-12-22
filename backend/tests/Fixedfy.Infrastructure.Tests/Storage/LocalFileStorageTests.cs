using Fixedfy.Application.Storage;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Storage;

/// <summary>
/// Prueba del proveedor local de almacenamiento que consume <c>/health/ready</c> (tarea 2.3).
/// Spec 001 solo pide que readiness compruebe <see cref="IFileStorage"/> sin exponer rutas: se
/// cubre roundtrip + contención de claves, sin validación de MIME (eso es spec 008).
/// </summary>
public sealed class LocalFileStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fixedfy-storage-tests", Guid.NewGuid().ToString("N"));
    private readonly IFileStorage _sut;

    public LocalFileStorageTests()
    {
        Directory.CreateDirectory(_root);
        _sut = new LocalFileStorage(
            Options.Create(new LocalFileStorageOptions { RootPath = _root }),
            NullLogger<LocalFileStorage>.Instance);
    }

    [Fact]
    public async Task LocalFileStorage_SaveAndRetrieve_Roundtrip()
    {
        var expected = new byte[] { 1, 2, 3, 42, 255, 0, 7 };

        var storageKey = await _sut.SaveAsync(new MemoryStream(expected), "image/png");

        Assert.False(string.IsNullOrWhiteSpace(storageKey));
        // Clave opaca: ni ruta absoluta ni separadores de sistema de ficheros.
        Assert.False(Path.IsPathRooted(storageKey));
        Assert.DoesNotContain(storageKey, _root, StringComparison.Ordinal);

        var stream = await _sut.OpenReadAsync(storageKey);
        Assert.NotNull(stream);

        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            Assert.Equal(expected, buffer.ToArray());
        }
    }

    [Fact]
    public async Task LocalFileStorage_PathTraversal_IsRejected()
    {
        // Una clave hostil no debe escapar de la raíz ni leer fuera de ella.
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _sut.OpenReadAsync("../../../../etc/passwd"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _sut.OpenReadAsync("..\\..\\secret.txt"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _sut.OpenReadAsync("/absolute/key.png"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _sut.OpenReadAsync("sub/dir/key.png"));

        // Y tras el rechazo, la raíz sigue sin objetos ajenos al roundtrip anterior.
        Assert.Empty(Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .Where(file => !Path.GetFileName(file).StartsWith('.')));
    }

    [Fact]
    public async Task LocalFileStorage_TestConnection_ReturnsTrueOnWritableRoot()
    {
        Assert.True(await _sut.TestConnectionAsync());

        // La sonda no deja artefactos que readiness pueda acumular.
        Assert.False(File.Exists(Path.Combine(_root, ".fixedfy-readiness-probe")));
    }

    [Fact]
    public async Task LocalFileStorage_TestConnection_ReturnsFalseWhenRootIsUnusable()
    {
        // Un fichero normal en lugar de directorio hace la raíz inservible: readiness debe degradar.
        var blockingFile = Path.Combine(_root, "not-a-directory");
        await File.WriteAllTextAsync(blockingFile, "x");

        var sut = new LocalFileStorage(
            Options.Create(new LocalFileStorageOptions { RootPath = Path.Combine(blockingFile, "sub") }),
            NullLogger<LocalFileStorage>.Instance);

        Assert.False(await sut.TestConnectionAsync());
    }

    /// <summary>BE-STOR-01 (spec 017): el mapa de extensiones cubre la allowlist D3 COMPLETA —
    /// para CADA content-type permitido (incluidos docx/xlsx/csv, que antes nacían «.bin») la
    /// clave del objeto lleva la extensión segura esperada, nunca «.bin».</summary>
    [Fact]
    public async Task LocalFileStorage_Save_AllowsMappedExtensionForEveryAllowlistedContentType()
    {
        var expectedByContentType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["application/pdf"] = ".pdf",
            ["image/png"] = ".png",
            ["image/jpeg"] = ".jpg",
            ["image/gif"] = ".gif",
            ["image/webp"] = ".webp",
            ["text/plain"] = ".txt",
            ["text/csv"] = ".csv",
            ["application/zip"] = ".zip",
            ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
            ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        };

        // La lista de partida es la allowlist D3 de Domain (misma fuente que la validación de
        // subida): si Domain añade un tipo sin mapeo, este test falla y el «.bin» no vuelve.
        Assert.Superset(expectedByContentType.Keys.ToHashSet(), StoredContentType.AllowedValues.ToHashSet());

        foreach (var contentType in StoredContentType.AllowedValues)
        {
            var storageKey = await _sut.SaveAsync(new MemoryStream([1, 2, 3]), contentType);

            var extension = Path.GetExtension(storageKey);
            Assert.Equal(expectedByContentType[contentType], extension);
            Assert.NotEqual(".bin", extension);
        }
    }

    /// <summary>Complemento del mapa BE-STOR-01: un tipo FUERA de la allowlist sigue cayendo en
    /// «.bin» (fail-closed cosmético; la validación real de tipos vive en Application/D3).</summary>
    [Fact]
    public async Task LocalFileStorage_Save_UnknownContentTypeFallsBackToBin()
    {
        var storageKey = await _sut.SaveAsync(new MemoryStream([1, 2, 3]), "application/x-unknown");

        Assert.Equal(".bin", Path.GetExtension(storageKey));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort en temp.
        }
    }
}
