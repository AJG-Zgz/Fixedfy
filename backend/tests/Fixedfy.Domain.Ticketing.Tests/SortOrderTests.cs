using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>SortOrder</c> (spec 005, §3): entero 1..100 con límites inclusivos.
/// </summary>
public class SortOrderTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    [InlineData(100)]
    public void SortOrder_Create_WithinInclusiveRange_Succeeds(int validValue)
    {
        var result = SortOrder.Create(validValue);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(validValue);
    }

    [Fact]
    public void SortOrder_Create_BelowMinimum_ReturnsFailure()
    {
        var result = SortOrder.Create(0);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SortOrder.BelowMinimum");
    }

    [Fact]
    public void SortOrder_Create_AboveMaximum_ReturnsFailure()
    {
        var result = SortOrder.Create(101);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SortOrder.AboveMaximum");
    }

    [Fact]
    public void SortOrder_Create_NegativeValue_ReturnsFailure()
    {
        var result = SortOrder.Create(-5);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SortOrder.BelowMinimum");
    }
}
