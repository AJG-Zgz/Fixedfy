using Fixedfy.Application.Ticketing.Files;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Saneado del filename del part multipart ANTES del Domain (spec 008, D8 — servicio puro):
/// separadores de ruta → '-', colapso de puntos (elimina '..'), sin caracteres de control,
/// recorte y caparón a 255. El VO <c>AttachmentFileName</c> revalida la forma RESULTANTE
/// fail-closed (decisión documentada: el saneado transforma, el Domain rechaza lo restante).
/// </summary>
public class FileNameSanitizerTests
{
    [Theory]
    [InlineData("  reporte.pdf  ", "reporte.pdf")]
    public void Sanitize_WhitespaceIsTrimmed(string raw, string expected)
    {
        FileNameSanitizer.Sanitize(raw).Should().Be(expected);
    }

    [Fact]
    public void Sanitize_PathTraversalIsNeutralized()
    {
        // '../x.pdf' → separador '-' → '..-x.pdf' → colapso de puntos → '.-x.pdf' (sin '..').
        FileNameSanitizer.Sanitize("../x.pdf").Should().Be(".-x.pdf");
    }

    [Theory]
    [InlineData(@"C:\Windows\evil.pdf", "C:-Windows-evil.pdf")]
    [InlineData("a/b/c.pdf", "a-b-c.pdf")]
    public void Sanitize_PathSeparatorsBecomeDash(string raw, string expected)
    {
        FileNameSanitizer.Sanitize(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData("....pdf", ".pdf")]
    [InlineData("a..b.txt", "a.b.txt")]
    public void Sanitize_DotRunsCollapseToSingleDot(string raw, string expected)
    {
        FileNameSanitizer.Sanitize(raw).Should().Be(expected);
    }

    [Fact]
    public void Sanitize_ControlCharactersAreRemoved()
    {
        FileNameSanitizer.Sanitize("bad\u0000\u001Fname\u007F.pdf").Should().Be("badname.pdf");
    }

    [Fact]
    public void Sanitize_OverMaxLengthIsCapped()
    {
        var sanitized = FileNameSanitizer.Sanitize(new string('a', 400) + ".pdf");

        sanitized.Length.Should().Be(FileNameSanitizer.MaxLength);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Sanitize_BlankInputReturnsEmptyForTheVoToReject(string? raw)
    {
        // El VO responde AttachmentFileName.Empty (fail-closed); el saneador jamás lanza.
        FileNameSanitizer.Sanitize(raw).Should().BeEmpty();
    }

    [Fact]
    public void Sanitize_LegitimateNamePassesThroughUnchanged()
    {
        FileNameSanitizer.Sanitize("foto-falla-2026.png").Should().Be("foto-falla-2026.png");
    }
}
