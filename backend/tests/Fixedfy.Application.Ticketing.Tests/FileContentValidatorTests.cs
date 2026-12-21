using Fixedfy.Application.Ticketing.Files;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Validación de contenido de adjuntos (spec 008, D3 — servicio puro, sin E/S): magic bytes
/// fail-closed (pdf/png/jpeg/gif/webp reales OK; exe <c>MZ</c> y html con MIME mentiroso →
/// <c>Attachment.InvalidType</c>), familia PK compartida por zip/docx/xlsx, familia textual
/// (text/plain, text/csv) aceptada por MIME declarado con heurística de byte NUL, límite de
/// 10 MB (<see cref="Attachment.MaxSizeBytes"/>) y allowlist del declarado.
/// </summary>
public class FileContentValidatorTests
{
    private readonly FileContentValidator _sut = new();

    private static MemoryStream Stream(params byte[] bytes) => new(bytes);

    private static byte[] Repeat(byte value, int count) => Enumerable.Repeat(value, count).ToArray();

    // ------------------------------------------------------------------ Firmas exactas

    [Fact]
    public void Validate_RealPdfWithPdfMimeType_Succeeds()
    {
        // Firma real: %PDF- + contenido de relleno (un pdf de 2 MB de la US-1 es indistinguible en forma).
        byte[] pdf = [.. "%PDF-1.7\n..."u8.ToArray(), .. Repeat(0x20, 100)];

        var result = _sut.Validate(Stream(pdf), StoredContentType.ApplicationPdf);

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be("application/pdf"); // forma canónica
        result.SizeBytes.Should().Be(pdf.Length);
    }

    [Fact]
    public void Validate_RealPng_Succeeds()
    {
        byte[] png = [.. PngHeader, .. Repeat(0x00, 20)];

        var result = _sut.Validate(Stream(png), StoredContentType.ImagePng);

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be("image/png");
    }

    [Fact]
    public void Validate_RealJpeg_Succeeds()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };

        var result = _sut.Validate(Stream(jpeg), StoredContentType.ImageJpeg);

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be("image/jpeg");
    }

    [Theory]
    [InlineData("GIF87a")]
    [InlineData("GIF89a")]
    public void Validate_RealGifBothVersions_Succeeds(string header)
    {
        byte[] gif = [.. System.Text.Encoding.ASCII.GetBytes(header), .. Repeat(0x00, 20)];

        var result = _sut.Validate(Stream(gif), StoredContentType.ImageGif);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Validate_RealWebp_Succeeds()
    {
        // RIFF....WEBP: la firma vive en los bytes 8..12.
        byte[] webp = [.. "RIFF"u8.ToArray(), 0x24, 0x00, 0x00, 0x00, .. "WEBP"u8.ToArray(), .. Repeat(0x00, 10)];

        var result = _sut.Validate(Stream(webp), StoredContentType.ImageWebp);

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be("image/webp");
    }

    [Theory]
    [InlineData("application/zip")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    public void Validate_ZipFamilyWithPkSignature_Succeeds(string declared)
    {
        // DECISIÓN: los OOXML comparten el contenedor zip (PK\x03\x04) — la firma acepta la
        // familia para los tres declarados (la extensión del nombre no es autoridad).
        byte[] zip = [0x50, 0x4B, 0x03, 0x04, .. Repeat(0x00, 20)];

        var result = _sut.Validate(Stream(zip), declared);

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be(declared);
    }

    // ------------------------------------------------------------------ Fail-closed

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/png")]
    public void Validate_ExeMasqueradingAsDeclaredMimeType_ReturnsInvalidType(string declared)
    {
        // MIME mentiroso: el contenido es un PE (MZ) — fail-closed aunque el declarado sea permitido.
        byte[] exe = [.. "MZ"u8.ToArray(), .. Repeat(0x00, 60)];

        var result = _sut.Validate(Stream(exe), declared);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    [Fact]
    public void Validate_HtmlMasqueradingAsPdf_ReturnsInvalidType()
    {
        byte[] html = [.. "<html><script>alert(1)</script>"u8.ToArray(), .. Repeat(0x20, 40)];

        var result = _sut.Validate(Stream(html), StoredContentType.ApplicationPdf);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    [Fact]
    public void Validate_ZipDeclaredButNonZipContent_ReturnsInvalidType()
    {
        byte[] notZip = [.. "not a zip at all...."u8.ToArray(), .. Repeat(0x00, 20)];

        var result = _sut.Validate(Stream(notZip), StoredContentType.ApplicationZip);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    [Fact]
    public void Validate_DeclaredTypeOutsideAllowlist_ReturnsInvalidType()
    {
        byte[] bytes = [.. "%PDF-1.7"u8.ToArray(), .. Repeat(0x20, 20)];

        var result = _sut.Validate(Stream(bytes), "application/x-msdownload");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    [Fact]
    public void Validate_EmptyDeclaredContentType_ReturnsInvalidType()
    {
        var result = _sut.Validate(Stream(0x25, 0x50), "   ");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    // ------------------------------------------------------------------ Textual

    [Fact]
    public void Validate_TextualFamilyWithDeclaredMimeType_Succeeds()
    {
        // DECISIÓN: text/plain y text/csv no tienen firma fiable → se acepta por el MIME
        // declarado (allowlist textual), sin exigir firmas inventadas.
        var csv = "id,producto,cantidad\n1,tornillo,50\n"u8.ToArray();

        var result = _sut.Validate(Stream(csv), StoredContentType.TextCsv);

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be("text/csv");
        result.SizeBytes.Should().Be(csv.Length);
    }

    [Fact]
    public void Validate_TextualWithNullByte_ReturnsInvalidType()
    {
        // Heurística fail-closed: un byte NUL en la primera muestra = binario disfrazado de texto.
        byte[] binary = [.. "id,producto\n"u8.ToArray(), (byte)0x00, (byte)0x01, (byte)0x02];

        var result = _sut.Validate(Stream(binary), StoredContentType.TextPlain);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    // ------------------------------------------------------------------ Tamaño

    [Fact]
    public void Validate_SizeOverLimit_ReturnsTooLargeWithoutReadingContent()
    {
        var oversized = new NonReadableLengthStream(Attachment.MaxSizeBytes + 1);

        var result = _sut.Validate(oversized, StoredContentType.TextPlain);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.TooLarge");
        oversized.ReadCalls.Should().Be(0); // capado SIN leer el contenido (413 inmediato)
    }

    [Fact]
    public void Validate_SizeExactlyAtLimit_IsAllowed()
    {
        // 10 MB exactos son PERMITIDOS (límite inclusivo, D3).
        var bytes = Repeat(0x41, 64); // muestra en forma textual; Length es lo que se capar
        var stream = new FixedLengthStream(Attachment.MaxSizeBytes, bytes);

        var result = _sut.Validate(stream, StoredContentType.TextPlain);

        result.IsSuccess.Should().BeTrue();
        result.SizeBytes.Should().Be(Attachment.MaxSizeBytes);
    }

    [Fact]
    public void Validate_EmptyContent_ReturnsInvalidSize()
    {
        var result = _sut.Validate(Stream(), StoredContentType.TextPlain);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidSize");
    }

    [Fact]
    public void Validate_ShortContentWithIncompleteSignature_ReturnsInvalidType()
    {
        // Una firma incompleta NO es coincidencia parcial: "%PD" no es un pdf (fail-closed).
        var result = _sut.Validate(Stream(0x25, 0x50, 0x44), StoredContentType.ApplicationPdf);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    // ------------------------------------------------------------------ Contrato del transporte

    [Fact]
    public void Validate_NonSeekableStream_ReturnsInvalidContent()
    {
        // Precondición de transporte violada (la Api memoriza el multipart): fail-closed.
        var result = _sut.Validate(new NonSeekableStream("MZ"u8.ToArray()), StoredContentType.ApplicationPdf);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidContent");
    }

    [Fact]
    public void Validate_SuccessRewindsStreamToZero()
    {
        // El storage copia ÍNTEGRO: tras validar, el stream debe quedar en posición 0.
        var content = Stream([.. PngHeader, .. Repeat(0x00, 20)]);

        var result = _sut.Validate(content, StoredContentType.ImagePng);

        result.IsSuccess.Should().BeTrue();
        content.Position.Should().Be(0);
    }

    [Fact]
    public void Validate_DeclaredTypeCaseInsensitive_IsAccepted()
    {
        var content = Stream([.. PngHeader, .. Repeat(0x00, 20)]);

        var result = _sut.Validate(content, "IMAGE/PNG");

        result.IsSuccess.Should().BeTrue();
        result.ContentType!.Value.Should().Be("image/png"); // se persiste la forma canónica
    }

    [Fact]
    public void Validate_DeclaredTypeWithParameters_IsRejected()
    {
        // Fail-closed: la forma canónica de la allowlist es sin parámetros (VO StoredContentType).
        var content = Stream("id,producto\n"u8.ToArray());

        var result = _sut.Validate(content, "text/csv; charset=utf-8");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Value.Code.Should().Be("Attachment.InvalidType");
    }

    private static byte[] PngHeader => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Stream posicionable que reporta una longitud fija sin contenido real leíble (capado sin E/S).</summary>
    private sealed class NonReadableLengthStream(long length) : MemoryStream([], writable: false)
    {
        public int ReadCalls { get; private set; }

        public override long Length => length;

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            return 0;
        }
    }

    /// <summary>Stream posicionable de longitud fija que entrega la muestra dada (límite inclusivo).</summary>
    private sealed class FixedLengthStream(long length, byte[] sample) : MemoryStream(sample, writable: false)
    {
        public override long Length => length;
    }

    /// <summary>Stream NO posicionable (contrato del transporte violado — fail-closed).</summary>
    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
    }
}
