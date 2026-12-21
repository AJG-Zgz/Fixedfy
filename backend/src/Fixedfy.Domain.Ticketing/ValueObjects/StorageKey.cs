using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Clave opaca de almacenamiento de un adjunto (spec 008 §3, D4): 1–128 caracteres tras
/// recortar, generada SIEMPRE por el puerto <c>IFileStorage</c> (Application) — nunca
/// derivada del nombre del fichero ni compuesta por Domain. Domain solo valida la FORMA
/// segura, fail-closed (spec §3): no vacía, dentro del tope, sin separadores de ruta
/// (<c>/</c> y <c>\</c>) y sin la secuencia <c>..</c> (path traversal imposible por
/// construcción; se rechaza igualmente por defensa en profundidad — cualquier ocurrencia
/// de <c>..</c>, no solo segmentos exactos, pues al estar los separadores prohibidos una
/// aparición parcial solo puede ser malformación). La ruta física y el proveedor nunca
/// viajan aquí (Ticketing no conoce storage, AGENTS §2/§7).
/// </summary>
public sealed class StorageKey : ValueObject
{
    public const int MinLength = 1;
    public const int MaxLength = 128;

    /// <summary>Clave ya recortada, tal como la devolvió el proveedor de storage.</summary>
    public string Value { get; }

    private StorageKey(string value) => Value = value;

    public static Result<StorageKey> Create(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Result.Failure<StorageKey>(new Error("StorageKey.Empty", "Storage key is required"));

        var trimmed = key.Trim();

        if (trimmed.Length > MaxLength)
            return Result.Failure<StorageKey>(new Error("StorageKey.TooLong", $"Storage key cannot exceed {MaxLength} characters"));

        if (trimmed.Contains('/') || trimmed.Contains('\\'))
            return Result.Failure<StorageKey>(new Error("StorageKey.PathSeparator", "Storage key cannot contain path separators"));

        if (trimmed.Contains(".."))
            return Result.Failure<StorageKey>(new Error("StorageKey.TraversalSegment", "Storage key cannot contain '..' segments"));

        return Result.Success(new StorageKey(trimmed));
    }

    public static implicit operator string(StorageKey key) => key.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
