using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>IncidentCommentId</c> (spec 007 §3): patrón idéntico a los ids Guid de
/// 005/006 (creación por la raíz, igualdad por valor, conversiones implícitas).
/// </summary>
public class IncidentCommentIdTests
{
    [Fact]
    public void IncidentCommentId_Create_GeneratesUniqueNonEmptyIds()
    {
        var first = IncidentCommentId.Create();
        var second = IncidentCommentId.Create();

        first.Value.Should().NotBeEmpty();
        second.Value.Should().NotBeEmpty();
        first.Should().NotBe(second);
    }

    [Fact]
    public void IncidentCommentId_From_KeepsValue()
    {
        var guid = Guid.NewGuid();

        var id = IncidentCommentId.From(guid);

        id.Value.Should().Be(guid);
    }

    [Fact]
    public void IncidentCommentId_ImplicitConversions_WorkBothWays()
    {
        var guid = Guid.NewGuid();

        IncidentCommentId id = guid;
        Guid back = id;

        id.Value.Should().Be(guid);
        back.Should().Be(guid);
    }

    [Fact]
    public void IncidentCommentId_IsEqualByValue()
    {
        var guid = Guid.NewGuid();

        IncidentCommentId.From(guid).Should().Be(IncidentCommentId.From(guid));
        IncidentCommentId.From(guid).Should().NotBe(IncidentCommentId.From(Guid.NewGuid()));
    }

    [Fact]
    public void IncidentCommentId_ToString_ReturnsGuid()
    {
        var guid = Guid.NewGuid();

        IncidentCommentId.From(guid).ToString().Should().Be(guid.ToString());
    }
}
