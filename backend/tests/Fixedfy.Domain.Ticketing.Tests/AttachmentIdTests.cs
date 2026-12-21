using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>AttachmentId</c> (spec 008 §3): patrón idéntico a
/// <c>IncidentCommentIdTests</c> de 007 — Guid generado por la raíz + <c>From</c> para EF.
/// </summary>
public class AttachmentIdTests
{
    [Fact]
    public void AttachmentId_Create_GeneratesNonEmptyGuid()
    {
        var id = AttachmentId.Create();

        id.Value.Should().NotBeEmpty();
    }

    [Fact]
    public void AttachmentId_Create_GeneratesUniqueValues()
    {
        var first = AttachmentId.Create();
        var second = AttachmentId.Create();

        first.Should().NotBe(second);
    }

    [Fact]
    public void AttachmentId_From_PreservesValue()
    {
        var guid = Guid.NewGuid();

        var id = AttachmentId.From(guid);

        id.Value.Should().Be(guid);
    }

    [Fact]
    public void AttachmentId_IsEqualByValue()
    {
        var guid = Guid.NewGuid();

        var first = AttachmentId.From(guid);
        var second = AttachmentId.From(guid);

        first.Should().Be(second);
        first.Should().NotBe(AttachmentId.From(Guid.NewGuid()));
    }

    [Fact]
    public void AttachmentId_ImplicitConversionToGuid_ReturnsValue()
    {
        var guid = Guid.NewGuid();

        Guid value = AttachmentId.From(guid);

        value.Should().Be(guid);
    }

    [Fact]
    public void AttachmentId_ImplicitConversionFromGuid_WrapsValue()
    {
        var guid = Guid.NewGuid();

        AttachmentId id = guid;

        id.Value.Should().Be(guid);
    }

    [Fact]
    public void AttachmentId_ToString_ReturnsGuidAsString()
    {
        var guid = Guid.NewGuid();

        AttachmentId.From(guid).ToString().Should().Be(guid.ToString());
    }
}
