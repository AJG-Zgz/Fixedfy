using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests de la raíz <c>Priority</c> (spec 005, T1): creación con orden, renombrado,
/// <c>SetSortOrder</c> (1..100), desactivar/reactivar idempotentes y eventos exactos por
/// operación.
/// </summary>
public class PriorityTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly OrganizationId Organization = OrganizationId.From(Guid.NewGuid());

    // ------------------------------------------------------------------ Create

    [Fact]
    public void Priority_Create_WithValidNameAndSortOrder_CreatesActivePriorityWithCreatedEvent()
    {
        var result = Priority.Create(Organization, "  Alta  ", 3, Clock);

        result.IsSuccess.Should().BeTrue();
        var priority = result.Value;
        priority.OrganizationId.Should().Be(Organization);
        priority.Name.Value.Should().Be("Alta");
        priority.NameKey.Should().Be("ALTA");
        priority.SortOrder.Value.Should().Be(3);
        priority.IsActive.Should().BeTrue();
        priority.CreatedAt.Should().Be(Clock.UtcNow);
        priority.UpdatedAt.Should().BeNull();

        var created = priority.DomainEvents.OfType<PriorityCreated>().Should().ContainSingle().Subject;
        created.PriorityId.Should().Be(priority.Id);
        created.OrganizationId.Should().Be(Organization);
        created.OccurredAt.Should().Be(Clock.UtcNow);
        priority.DomainEvents.Should().HaveCount(1); // exactamente los esperados por la operación
    }

    [Fact]
    public void Priority_Create_InvalidName_ReturnsFailure()
    {
        var result = Priority.Create(Organization, "   ", 1, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.InvalidName");
    }

    [Fact]
    public void Priority_Create_TooLongName_ReturnsFailure()
    {
        var tooLong = new string('a', TaxonomyName.MaxLength + 1);

        var result = Priority.Create(Organization, tooLong, 1, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.InvalidName");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-1)]
    public void Priority_Create_InvalidSortOrder_ReturnsFailure(int invalidSortOrder)
    {
        var result = Priority.Create(Organization, "Alta", invalidSortOrder, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.InvalidSortOrder");
    }

    // ------------------------------------------------------------------ Rename

    [Fact]
    public void Priority_Rename_ValidName_UpdatesNameAndRecalculatesNameKeyWithEvent()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddHours(1));

        var result = priority.Rename(" alta ", laterClock);

        result.IsSuccess.Should().BeTrue();
        priority.Name.Value.Should().Be("alta");
        priority.NameKey.Should().Be("ALTA"); // recalculado
        priority.SortOrder.Value.Should().Be(3); // no se toca
        priority.UpdatedAt.Should().Be(laterClock.UtcNow);

        priority.DomainEvents.OfType<PriorityUpdated>().Should().ContainSingle();
        priority.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Priority_Rename_InvalidName_ReturnsFailureWithoutMutatingOrEmittingEvents()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.ClearDomainEvents();
        var nameKeyBefore = priority.NameKey;

        var result = priority.Rename("", Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.InvalidName");
        priority.NameKey.Should().Be(nameKeyBefore);
        priority.UpdatedAt.Should().BeNull();
        priority.DomainEvents.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ SortOrder

    [Fact]
    public void Priority_SetSortOrder_ValidValue_UpdatesWithEvent()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddMinutes(5));

        var result = priority.SetSortOrder(4, laterClock);

        result.IsSuccess.Should().BeTrue();
        priority.SortOrder.Value.Should().Be(4);
        priority.UpdatedAt.Should().Be(laterClock.UtcNow);
        priority.DomainEvents.OfType<PriorityUpdated>().Should().ContainSingle();
        priority.DomainEvents.Should().HaveCount(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Priority_SetSortOrder_OutOfRange_ReturnsFailureWithoutMutatingOrEmittingEvents(int invalidSortOrder)
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.ClearDomainEvents();

        var result = priority.SetSortOrder(invalidSortOrder, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.InvalidSortOrder");
        priority.SortOrder.Value.Should().Be(3);
        priority.UpdatedAt.Should().BeNull();
        priority.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Priority_SetSortOrder_BoundaryValues_AreAccepted()
    {
        var minPriority = Priority.Create(Organization, "Min", 1, Clock).Value;
        var maxPriority = Priority.Create(Organization, "Max", 100, Clock).Value;
        minPriority.ClearDomainEvents();
        maxPriority.ClearDomainEvents();

        minPriority.SetSortOrder(SortOrder.MinValue, Clock).IsSuccess.Should().BeTrue();
        maxPriority.SetSortOrder(SortOrder.MaxValue, Clock).IsSuccess.Should().BeTrue();

        minPriority.SortOrder.Value.Should().Be(1);
        maxPriority.SortOrder.Value.Should().Be(100);
    }

    // ------------------------------------------------------------------ Deactivate / Reactivate

    [Fact]
    public void Priority_Deactivate_ActivePriority_SetsInactiveWithEvent()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddMinutes(5));

        var result = priority.Deactivate(laterClock);

        result.IsSuccess.Should().BeTrue();
        priority.IsActive.Should().BeFalse();
        priority.UpdatedAt.Should().Be(laterClock.UtcNow);
        priority.DomainEvents.OfType<PriorityUpdated>().Should().ContainSingle();
        priority.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Priority_Deactivate_AlreadyInactive_IsIdempotentNoOp()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.Deactivate(Clock);
        priority.ClearDomainEvents();
        var updatedAtBefore = priority.UpdatedAt;

        var result = priority.Deactivate(Clock);

        result.IsSuccess.Should().BeTrue();
        priority.IsActive.Should().BeFalse();
        priority.UpdatedAt.Should().Be(updatedAtBefore);
        priority.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Priority_Reactivate_InactivePriority_SetsActiveWithEvent()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.Deactivate(Clock);
        priority.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddMinutes(10));

        var result = priority.Reactivate(laterClock);

        result.IsSuccess.Should().BeTrue();
        priority.IsActive.Should().BeTrue();
        priority.UpdatedAt.Should().Be(laterClock.UtcNow);
        priority.DomainEvents.OfType<PriorityUpdated>().Should().ContainSingle();
        priority.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Priority_Reactivate_AlreadyActive_IsIdempotentNoOp()
    {
        var priority = Priority.Create(Organization, "Alta", 3, Clock).Value;
        priority.ClearDomainEvents();

        var result = priority.Reactivate(Clock);

        result.IsSuccess.Should().BeTrue();
        priority.IsActive.Should().BeTrue();
        priority.UpdatedAt.Should().BeNull();
        priority.DomainEvents.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ NameKey (unicidad)

    [Fact]
    public void Priority_NameKey_SameNameDifferentCaseAndSpaces_IsEqual()
    {
        var a = Priority.Create(Organization, "Media", 2, Clock).Value;
        var b = Priority.Create(Organization, " media", 2, Clock).Value;

        a.NameKey.Should().Be(b.NameKey);
    }
}
