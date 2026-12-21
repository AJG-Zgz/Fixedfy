using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>AttachmentFileName</c> (spec 008 §3): 1–255 tras recortar, sin
/// separadores de ruta, sin caracteres de control y sin la secuencia <c>..</c>
/// (fail-closed). El saneado agresivo del part multipart lo hace Application; Domain
/// revalida la forma resultante.
/// </summary>
public class AttachmentFileNameTests
{
    [Fact]
    public void AttachmentFileName_Create_WithValidName_TrimsAndStores()
    {
        var result = AttachmentFileName.Create("  informe-final.pdf  ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("informe-final.pdf");
    }

    [Theory]
    [InlineData("C:\\temp\\informe.pdf")]
    [InlineData("ruta/informe.pdf")]
    [InlineData("\\raiz.pdf")]
    [InlineData("informe.pdf\\")]
    public void AttachmentFileName_Create_WithPathSeparators_Rejects(string fileName)
    {
        var result = AttachmentFileName.Create(fileName);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.PathSeparators");
    }

    [Theory]
    [InlineData("../informe.pdf")] // separador + '..': se detecta primero el separador (fail-closed igualmente)
    public void AttachmentFileName_Create_WithPathSeparatorsAndTraversal_RejectsAsSeparatorFirst(string fileName)
    {
        var result = AttachmentFileName.Create(fileName);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.PathSeparators");
    }

    [Theory]
    [InlineData("informe\u0000.pdf")] // NUL
    [InlineData("informe\n.pdf")]    // salto de línea
    [InlineData("informe\u001b.pdf")] // escape (control)
    public void AttachmentFileName_Create_WithControlCharacters_Rejects(string fileName)
    {
        var result = AttachmentFileName.Create(fileName);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.InvalidCharacters");
    }

    [Theory]
    [InlineData("..")]
    [InlineData("informe..pdf")]
    public void AttachmentFileName_Create_WithTraversalSegment_Rejects(string fileName)
    {
        var result = AttachmentFileName.Create(fileName);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.TraversalSegment");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AttachmentFileName_Create_WithEmptyOrWhitespace_ReturnsEmpty(string fileName)
    {
        var result = AttachmentFileName.Create(fileName);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.Empty");
    }

    [Fact]
    public void AttachmentFileName_Create_WithNull_ReturnsEmpty()
    {
        var result = AttachmentFileName.Create(null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.Empty");
    }

    [Fact]
    public void AttachmentFileName_Create_WithMaxLengthPlusOne_ReturnsTooLong()
    {
        var result = AttachmentFileName.Create(new string('a', AttachmentFileName.MaxLength + 1));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.TooLong");
    }

    [Fact]
    public void AttachmentFileName_Create_WithExactMaxLength_Accepts()
    {
        var result = AttachmentFileName.Create(new string('a', AttachmentFileName.MaxLength));

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().HaveLength(AttachmentFileName.MaxLength);
    }

    [Fact]
    public void AttachmentFileName_IsEqualByValue()
    {
        var first = AttachmentFileName.Create("mismo.pdf").Value;
        var second = AttachmentFileName.Create("mismo.pdf").Value;

        first.Should().Be(second);
        first.Should().NotBe(AttachmentFileName.Create("otro.pdf").Value);
    }

    [Fact]
    public void AttachmentFileName_ToString_ReturnsValue()
    {
        var fileName = AttachmentFileName.Create("informe.pdf").Value;

        fileName.ToString().Should().Be("informe.pdf");
    }

    [Fact]
    public void AttachmentFileName_ImplicitConversionToString_ReturnsValue()
    {
        var fileName = AttachmentFileName.Create("informe.pdf").Value;

        string value = fileName;

        value.Should().Be("informe.pdf");
    }
}
