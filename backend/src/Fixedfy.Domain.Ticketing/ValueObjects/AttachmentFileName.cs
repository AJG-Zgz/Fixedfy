using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Nombre de fichero de un adjunto (spec 008 §3): 1–255 caracteres tras recortar, SIN
/// separadores de ruta (<c>/</c> y <c>\</c>), sin caracteres de control y sin la secuencia
/// <c>..</c> (fail-closed). El saneado agresivo del filename del part multipart lo hace
/// Application (D8); Domain revalida la forma RESULTANTE como invariante del agregado —
/// cualquier cosa sospechosa se rechaza, nunca se transforma aquí. El nombre no participa
/// en la clave de storage (D4: opaca, generada por el puerto).
/// </summary>
public sealed class AttachmentFileName : ValueObject
{
    public const int MinLength = 1;
    public const int MaxLength = 255;

    /// <summary>Nombre ya recortado, tal como se almacena y expone en API.</summary>
    public string Value { get; }

    private AttachmentFileName(string value) => Value = value;

    public static Result<AttachmentFileName> Create(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return Result.Failure<AttachmentFileName>(new Error("AttachmentFileName.Empty", "File name is required"));

        var trimmed = fileName.Trim();

        if (trimmed.Length > MaxLength)
            return Result.Failure<AttachmentFileName>(new Error("AttachmentFileName.TooLong", $"File name cannot exceed {MaxLength} characters"));

        if (trimmed.Contains('/') || trimmed.Contains('\\'))
            return Result.Failure<AttachmentFileName>(new Error("AttachmentFileName.PathSeparators", "File name cannot contain path separators"));

        if (trimmed.Any(char.IsControl))
            return Result.Failure<AttachmentFileName>(new Error("AttachmentFileName.InvalidCharacters", "File name cannot contain control characters"));

        if (trimmed.Contains(".."))
            return Result.Failure<AttachmentFileName>(new Error("AttachmentFileName.TraversalSegment", "File name cannot contain '..' segments"));

        return Result.Success(new AttachmentFileName(trimmed));
    }

    public static implicit operator string(AttachmentFileName fileName) => fileName.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
