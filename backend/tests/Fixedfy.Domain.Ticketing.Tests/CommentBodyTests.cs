using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>CommentBody</c> (spec 007 §3): 1–5.000 caracteres tras recortar,
/// Markdown almacenado tal cual.
/// </summary>
public class CommentBodyTests
{
    [Fact]
    public void CommentBody_Create_WithValidText_TrimsAndStores()
    {
        var result = CommentBody.Create("  Hola, **adjunto** captura\nGracias  ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("Hola, **adjunto** captura\nGracias");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CommentBody_Create_WithEmptyOrWhitespace_ReturnsEmpty(string body)
    {
        var result = CommentBody.Create(body);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.Empty");
    }

    [Fact]
    public void CommentBody_Create_WithNull_ReturnsEmpty()
    {
        var result = CommentBody.Create(null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.Empty");
    }

    [Fact]
    public void CommentBody_Create_WithMaxLengthPlusOne_ReturnsTooLong()
    {
        var result = CommentBody.Create(new string('a', CommentBody.MaxLength + 1));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.TooLong");
    }

    [Fact]
    public void CommentBody_Create_WithExactMaxLength_Accepts()
    {
        var result = CommentBody.Create(new string('a', CommentBody.MaxLength));

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().HaveLength(CommentBody.MaxLength);
    }

    [Fact]
    public void CommentBody_IsEqualByValue()
    {
        var first = CommentBody.Create("Cuerpo igual").Value;
        var second = CommentBody.Create("Cuerpo igual").Value;

        first.Should().Be(second);
        first.Should().NotBe(CommentBody.Create("Cuerpo distinto").Value);
    }

    [Fact]
    public void CommentBody_ToString_ReturnsValue()
    {
        var body = CommentBody.Create("Texto").Value;

        body.ToString().Should().Be("Texto");
    }

    [Fact]
    public void CommentBody_ImplicitConversionToString_ReturnsValue()
    {
        var body = CommentBody.Create("Texto con operador").Value;

        string value = body;

        value.Should().Be("Texto con operador");
    }
}
