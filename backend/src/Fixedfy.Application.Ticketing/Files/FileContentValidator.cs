using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Files;

/// <summary>
/// Servicio PURO de validación de contenido de adjuntos (spec 008, D3): allowlist de
/// content-types + verificación de magic bytes sobre el contenido REAL, fail-closed. Sin E/S:
/// solo lee el flujo que la Api (T4) le entrega ya memorizado y posicionable (precondición del
/// transporte — la Api memoriza la sección multipart, con lo que <c>CanSeek</c> es
/// <see langword="true"/>); Application JAMÁS buffers el fichero completo por su cuenta (§8.3
/// del plan: el límite se capar AQUÍ, leyendo solo la primera muestra).
/// </summary>
/// <remarks>
/// <para>
/// <b>Decisiones documentadas (ratificadas en la tarea T2)</b>:
/// <list type="bullet">
/// <item><b>Tamaño</b>: se mide con <see cref="Stream.Length"/> del stream posicionable (es el
/// tamaño REAL del contenido ya recibido por el transporte, no un header del cliente) y se
/// compara contra <see cref="Attachment.MaxSizeBytes"/>. Excedido →
/// <see cref="AttachmentErrors.TooLarge"/> (413) SIN leer el contenido. Vacío (0 bytes) →
/// <see cref="AttachmentErrors.InvalidSize"/> (el agregado exige <c>SizeBytes &gt; 0</c>).</item>
/// <item><b>Allowlist</b>: el content-type declarado DEBE pertenecer a
/// <see cref="StoredContentType.AllowedValues"/> (comparación case-insensitive sobre la forma
/// canónica); fuera de la lista → <see cref="AttachmentErrors.InvalidType"/> (415). El handler
/// persiste la forma CANÓNICA (minúsculas, sin parámetros) devuelta aquí.</item>
/// <item><b>Magic bytes</b>: firma exacta de los tipos binarios de la allowlist — pdf
/// <c>%PDF-</c>, png <c>\x89PNG\r\n\x1a\n</c>, jpeg <c>FF D8 FF</c>, gif <c>GIF87a/GIF89a</c>,
/// webp <c>RIFF....WEBP</c>, zip/docx/xlsx <c>PK\x03\x04</c>. Contenido que no coincide →
/// <see cref="AttachmentErrors.InvalidType"/> (fail-closed: un exe <c>MZ</c> o un html con MIME
/// mentiroso se rechazan aunque el declarado sea pdf).</item>
/// <item><b>zip/docx/xlsx</b>: los tres OOXML comparten la firma <c>PK\x03\x04</c> del
/// contenedor zip — la firma NO distingue entre ellos, de modo que (decisión) se acepta la
/// FAMILIA PK para los tres tipos declarados sin cruzar la firma con la extensión del nombre:
/// el nombre es contenido del usuario y la confianza residiría en el atacante. Fail-closed:
/// lo que NO empieza con PK se rechaza para los tres.</item>
/// <item><b>text/plain y text/csv</b>: no tienen firma fiable (los bytes de texto son libres).
/// Decisión: se ACEPTA por el content-type declarado si pertenece a la allowlist textual
/// (el MIME declarado basta para la familia textual) AÑADIENDO una heurística fail-closed de
/// binario: si la primera muestra contiene UN SOLO byte nulo (<c>\x00</c>), el fichero es
/// binario disfrazado de texto → <see cref="AttachmentErrors.InvalidType"/>. Es heurística (un
/// CSV/texto legítimo jamás contiene NUL en UTF-8/ASCII; un binario casi siempre sí en los
/// primeros 64 bytes) — se DOCUMENTA como tal, no como garantía criptográfica; el hook de
/// antivirus (ClamAV, v1.1, D7) es la capa siguiente.</item>
/// <item><b>Muestra</b>: <see cref="SampleSize"/> = 64 bytes (la firma más larga — webp —
/// necesita 12; 64 da margen a la heurística de NUL). Si el fichero es más corto, se compara
/// con lo disponible (una firma incompleta NO se considera coincidencia parcial: falla).</item>
/// <item><b>Posición del stream</b>: tras validar, el stream se REBOBINAR a 0 para que
/// <c>IFileStorage.SaveAsync</c> copie el contenido ÍNTEGRO (contrato del puerto). El stream no
/// posicionable se rechaza con <see cref="AttachmentErrors.InvalidContent"/> (400, contrato del
/// transporte) — nunca se adivina el contenido.</item>
/// </list>
/// </para>
/// </remarks>
public interface IFileContentValidator
{
    /// <summary>
    /// Valida el contenido (tamaño ≤ 10 MB, allowlist del tipo declarado, magic bytes
    /// fail-closed). Precondición: stream memorizado y posicionable (lo garantiza la Api/T4 al
    /// memorizar la sección multipart). Deja el stream en posición 0 cuando devuelve éxito.
    /// </summary>
    FileContentValidation Validate(Stream content, string declaredContentType);
}

/// <summary>Implementación PURA de la validación (sin E/S: solo la muestra inicial del stream) — testeable sin IO (D3).</summary>
public sealed class FileContentValidator : IFileContentValidator
{
    /// <summary>Tamaño de la muestra inicial para magic bytes + heurística de binario textual.</summary>
    public const int SampleSize = 64;

    public FileContentValidation Validate(Stream content, string declaredContentType)
    {
        if (content is null || !content.CanSeek)
        {
            // Contrato del transporte violado: la Api memoriza la sección multipart antes de
            // invocar el caso de uso. Fail-closed, sin adivinar (defensa en profundidad).
            return FileContentValidation.Failure(AttachmentErrors.InvalidContent);
        }

        // Tamaño REAL del contenido ya recibido (no un header del cliente): el capado de D3.
        var sizeBytes = content.Length;
        if (sizeBytes > Attachment.MaxSizeBytes)
        {
            return FileContentValidation.Failure(AttachmentErrors.TooLarge);
        }

        if (sizeBytes == 0)
        {
            return FileContentValidation.Failure(AttachmentErrors.InvalidSize);
        }

        // Content-type declarado: debe pertenecer a la allowlist (forma canónica, sin parámetros).
        var declared = StoredContentType.Create(declaredContentType);
        if (declared.IsFailure)
        {
            return FileContentValidation.Failure(AttachmentErrors.InvalidType);
        }

        // Magic bytes sobre la muestra inicial; rebobinar para que el storage copie el TODO.
        content.Seek(0, SeekOrigin.Begin);
        var sample = new byte[Math.Min((int)sizeBytes, SampleSize)];
        var read = ReadFully(content, sample);
        if (read < sample.Length)
        {
            // El stream se acortó bajo nuestros pies (transporte defectuoso): fail-closed.
            return FileContentValidation.Failure(AttachmentErrors.InvalidContent);
        }

        if (!MatchesFamily(declared.Value.Value, sample))
        {
            return FileContentValidation.Failure(AttachmentErrors.InvalidType);
        }

        content.Seek(0, SeekOrigin.Begin);
        return FileContentValidation.Success(declared.Value, sizeBytes);
    }

    /// <summary>Lectura tolerante a flujos parciales (evita el <c>Read</c> único, que puede devolver menos bytes).</summary>
    private static int ReadFully(Stream content, byte[] sample)
    {
        var total = 0;
        while (total < sample.Length)
        {
            var read = content.Read(sample, total, sample.Length - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <summary>
    /// ¿Confirma la muestra la FAMILIA del content-type declarado? Fall-closed: firma exacta
    /// para los tipos binarios; para los textuales, ausencia de bytes NUL (heurística de
    /// binario disfrazado — ver remarks).
    /// </summary>
    private static bool MatchesFamily(string canonicalContentType, byte[] sample)
    {
        return canonicalContentType switch
        {
            StoredContentType.ApplicationPdf => HasPrefix(sample, PdfSignature),
            StoredContentType.ImagePng => HasPrefix(sample, PngSignature),
            StoredContentType.ImageJpeg => HasPrefix(sample, JpegSignature),
            StoredContentType.ImageGif => HasPrefix(sample, Gif87aSignature) || HasPrefix(sample, Gif89aSignature),
            StoredContentType.ImageWebp => sample.Length >= 12
                && HasPrefix(sample, RiffSignature)
                && HasPrefixAt(sample, WebpSignature, offset: 8),
            StoredContentType.ApplicationZip
                or StoredContentType.ApplicationDocx
                or StoredContentType.ApplicationXlsx => HasPrefix(sample, ZipSignature),
            // Familia textual (text/plain, text/csv): sin firma fiable → se acepta por el MIME
            // declarado, salvo byte NUL (binario disfrazado de texto → fail-closed).
            StoredContentType.TextPlain or StoredContentType.TextCsv => !sample.Contains((byte)0),
            // La allowlist la fija el VO; este switch la replica como defensa en profundidad.
            _ => false,
        };
    }

    private static readonly byte[] PdfSignature = [(byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-'];
    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Gif87aSignature = "GIF87a"u8.ToArray();
    private static readonly byte[] Gif89aSignature = "GIF89a"u8.ToArray();
    private static readonly byte[] RiffSignature = "RIFF"u8.ToArray();
    private static readonly byte[] WebpSignature = "WEBP"u8.ToArray();
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    private static bool HasPrefix(byte[] data, byte[] signature) =>
        data.Length >= signature.Length && data.AsSpan(0, signature.Length).SequenceEqual(signature);

    private static bool HasPrefixAt(byte[] data, byte[] signature, int offset) =>
        data.Length >= offset + signature.Length
        && data.AsSpan(offset, signature.Length).SequenceEqual(signature);
}

/// <summary>Resultado de la validación de contenido: éxito con el tamaño medido y el tipo canónico, o el error uniforme (413/415/422/400).</summary>
public sealed record FileContentValidation(Error? Error, long SizeBytes, StoredContentType? ContentType)
{
    /// <summary><see langword="true"/> si el contenido pasó la allowlist y las magic bytes.</summary>
    public bool IsSuccess => Error is null;

    public bool IsFailure => !IsSuccess;

    public static FileContentValidation Success(StoredContentType contentType, long sizeBytes) =>
        new(null, sizeBytes, contentType);

    public static FileContentValidation Failure(Error error) =>
        new(error, 0, null);
}
