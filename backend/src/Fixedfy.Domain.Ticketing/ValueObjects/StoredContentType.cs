using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Content-type almacenado de un adjunto (spec 008 §3, D3): SOLO se aceptan los valores de
/// la allowlist D3, en su forma canónica y sin parámetros (fail-closed: un valor con
/// <c>; charset=</c> u otro sufijo no es un valor de la lista). La comparación es
/// case-insensitive y se almacena normalizada a minúsculas (cánona). Las constantes se
/// exponen públicamente para que Application (allowlist + magic bytes del sniffing) y
/// Infrastructure (mapeo/longitud de columna) reusen la MISMA lista sin duplicar. OJO: la
/// verificación de magic bytes la aplica Application contra el contenido real — Domain solo
/// valida que el content-type declarado pertenece a la lista.
/// </summary>
public sealed class StoredContentType : ValueObject
{
    public const string ApplicationPdf = "application/pdf";
    public const string ImagePng = "image/png";
    public const string ImageJpeg = "image/jpeg";
    public const string ImageGif = "image/gif";
    public const string ImageWebp = "image/webp";
    public const string TextPlain = "text/plain";
    public const string TextCsv = "text/csv";
    public const string ApplicationZip = "application/zip";
    public const string ApplicationDocx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string ApplicationXlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Allowlist D3 en su forma canónica (orden estable para pruebas y reuso).</summary>
    public static readonly string[] AllowedValues =
    [
        ApplicationPdf,
        ImagePng,
        ImageJpeg,
        ImageGif,
        ImageWebp,
        TextPlain,
        TextCsv,
        ApplicationZip,
        ApplicationDocx,
        ApplicationXlsx,
    ];

    /// <summary>Content-type en su forma canónica (minúsculas), tal como se persiste.</summary>
    public string Value { get; }

    private StoredContentType(string value) => Value = value;

    public static Result<StoredContentType> Create(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return Result.Failure<StoredContentType>(new Error("StoredContentType.Empty", "Content type is required"));

        var normalized = contentType.Trim().ToLowerInvariant();

        if (!AllowedValues.Contains(normalized))
            return Result.Failure<StoredContentType>(new Error("StoredContentType.NotAllowed", $"Content type is not allowed (allowlist D3)"));

        return Result.Success(new StoredContentType(normalized));
    }

    public static implicit operator string(StoredContentType contentType) => contentType.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
