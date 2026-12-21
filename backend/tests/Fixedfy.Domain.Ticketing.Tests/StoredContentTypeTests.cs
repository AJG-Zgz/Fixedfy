using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>StoredContentType</c> (spec 008 §3, D3): solo la allowlist de 10 valores
/// se acepta (case-insensitive, sin parámetros), fail-closed con cualquier otro. Los magic
/// bytes los aplica Application contra el contenido; Domain solo valida la pertenencia a
/// la lista.
/// </summary>
public class StoredContentTypeTests
{
    [Theory]
    [InlineData(StoredContentType.ApplicationPdf)]
    [InlineData(StoredContentType.ImagePng)]
    [InlineData(StoredContentType.ImageJpeg)]
    [InlineData(StoredContentType.ImageGif)]
    [InlineData(StoredContentType.ImageWebp)]
    [InlineData(StoredContentType.TextPlain)]
    [InlineData(StoredContentType.TextCsv)]
    [InlineData(StoredContentType.ApplicationZip)]
    [InlineData(StoredContentType.ApplicationDocx)]
    [InlineData(StoredContentType.ApplicationXlsx)]
    public void StoredContentType_Create_WithEachAllowedValue_AcceptsAndCanonicalizes(string contentType)
    {
        var result = StoredContentType.Create(contentType);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(contentType); // la constante ya está en forma canónica
    }

    [Theory]
    [InlineData("APPLICATION/PDF")]
    [InlineData(" Image/PNG ")]
    public void StoredContentType_Create_IsCaseInsensitiveAndTrims(string contentType)
    {
        var result = StoredContentType.Create(contentType);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(contentType.Trim().ToLowerInvariant());
    }

    [Theory]
    [InlineData("application/x-msdownload")]
    [InlineData("text/html")]
    [InlineData("application/octet-stream")]
    [InlineData("application/pdf.exe")]
    [InlineData("application/pdf; charset=utf-8")] // parámetros: no es un valor de la lista (fail-closed)
    [InlineData("image")]
    public void StoredContentType_Create_WithUnknownValue_ReturnsNotAllowed(string contentType)
    {
        var result = StoredContentType.Create(contentType);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StoredContentType.NotAllowed");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StoredContentType_Create_WithMissingValue_ReturnsEmpty(string? contentType)
    {
        var result = StoredContentType.Create(contentType);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StoredContentType.Empty");
    }

    [Fact]
    public void StoredContentType_AllowedValues_ContainsExactlyTheD3Allowlist()
    {
        StoredContentType.AllowedValues.Should().HaveCount(10);
        StoredContentType.AllowedValues.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void StoredContentType_IsEqualByValue()
    {
        var first = StoredContentType.Create("application/pdf").Value;
        var second = StoredContentType.Create("APPLICATION/PDF").Value;

        first.Should().Be(second); // igualdad por valor canónico
        first.Should().NotBe(StoredContentType.Create("image/png").Value);
    }

    [Fact]
    public void StoredContentType_ToString_ReturnsValue()
    {
        var contentType = StoredContentType.Create("application/pdf").Value;

        contentType.ToString().Should().Be("application/pdf");
    }

    [Fact]
    public void StoredContentType_ImplicitConversionToString_ReturnsValue()
    {
        var contentType = StoredContentType.Create("application/pdf").Value;

        string value = contentType;

        value.Should().Be("application/pdf");
    }
}
