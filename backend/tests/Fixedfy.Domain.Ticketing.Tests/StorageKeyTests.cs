using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>StorageKey</c> (spec 008 §3/D4): 1–128 caracteres, fail-closed contra
/// separadores de ruta y la secuencia <c>..</c>. La clave real la genera
/// <c>IFileStorage</c>; Domain solo valida la forma.
/// </summary>
public class StorageKeyTests
{
    [Theory]
    [InlineData("att/2026/01/abc123")]
    [InlineData("att\\2026\\abc123")]
    [InlineData("/leading-slash")]
    [InlineData("trailing-slash/")]
    public void StorageKey_Create_WithPathSeparators_Rejects(string key)
    {
        var result = StorageKey.Create(key);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StorageKey.PathSeparator");
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a..b")]
    public void StorageKey_Create_WithTraversalSegment_Rejects(string key)
    {
        var result = StorageKey.Create(key);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StorageKey.TraversalSegment");
    }

    [Theory]
    [InlineData("att/informe")]
    [InlineData("att\\informe")]
    [InlineData("att/../../etc")]
    public void StorageKey_Create_WithPathSeparatorsAndTraversal_RejectsAsSeparatorFirst(string key)
    {
        // Orden de validación: los separadores se detectan ANTES que la secuencia '..' —
        // fail-closed en ambos casos; el código que llega es el de separadores.
        var result = StorageKey.Create(key);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StorageKey.PathSeparator");
    }

    [Fact]
    public void StorageKey_Create_WithValidKey_TrimsAndStores()
    {
        var result = StorageKey.Create("  8f3c1e4a2b7d  ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("8f3c1e4a2b7d");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void StorageKey_Create_WithEmptyOrWhitespace_ReturnsEmpty(string key)
    {
        var result = StorageKey.Create(key);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StorageKey.Empty");
    }

    [Fact]
    public void StorageKey_Create_WithNull_ReturnsEmpty()
    {
        var result = StorageKey.Create(null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StorageKey.Empty");
    }

    [Fact]
    public void StorageKey_Create_WithMaxLengthPlusOne_ReturnsTooLong()
    {
        var result = StorageKey.Create(new string('k', StorageKey.MaxLength + 1));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("StorageKey.TooLong");
    }

    [Fact]
    public void StorageKey_Create_WithExactMaxLength_Accepts()
    {
        var result = StorageKey.Create(new string('k', StorageKey.MaxLength));

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().HaveLength(StorageKey.MaxLength);
    }

    [Fact]
    public void StorageKey_IsEqualByValue()
    {
        var first = StorageKey.Create("mismo-key").Value;
        var second = StorageKey.Create("mismo-key").Value;

        first.Should().Be(second);
        first.Should().NotBe(StorageKey.Create("otro-key").Value);
    }

    [Fact]
    public void StorageKey_ToString_ReturnsValue()
    {
        var key = StorageKey.Create("clave-opaca").Value;

        key.ToString().Should().Be("clave-opaca");
    }

    [Fact]
    public void StorageKey_ImplicitConversionToString_ReturnsValue()
    {
        var key = StorageKey.Create("clave-con-operador").Value;

        string value = key;

        value.Should().Be("clave-con-operador");
    }
}
