using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests de la raíz <c>Category</c> (spec 005, T1): creación, renombrado (con recálculo de
/// <c>NameKey</c>), descripción, desactivar/reactivar idempotentes y eventos exactos por
/// operación (sin borrado físico, regla 1).
/// </summary>
public class CategoryTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly OrganizationId Organization = OrganizationId.From(Guid.NewGuid());

    // ------------------------------------------------------------------ Create

    [Fact]
    public void Category_Create_WithValidName_CreatesActiveCategoryWithCreatedEvent()
    {
        var result = Category.Create(Organization, "  Hardware  ", null, Clock);

        result.IsSuccess.Should().BeTrue();
        var category = result.Value;
        category.OrganizationId.Should().Be(Organization);
        category.Name.Value.Should().Be("Hardware");
        category.NameKey.Should().Be("HARDWARE");
        category.Description.Should().BeNull();
        category.IsActive.Should().BeTrue();
        category.CreatedAt.Should().Be(Clock.UtcNow);
        category.UpdatedAt.Should().BeNull();

        var created = category.DomainEvents.OfType<CategoryCreated>().Should().ContainSingle().Subject;
        created.CategoryId.Should().Be(category.Id);
        created.OrganizationId.Should().Be(Organization);
        created.OccurredAt.Should().Be(Clock.UtcNow);
        category.DomainEvents.Should().HaveCount(1); // exactamente los esperados por la operación
    }

    [Fact]
    public void Category_Create_WithDescription_SetsTrimmedDescription()
    {
        var result = Category.Create(Organization, "Hardware", "  Equipamiento físico del cliente  ", Clock);

        result.Value.Description.Should().NotBeNull();
        result.Value.Description!.Value.Should().Be("Equipamiento físico del cliente");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("x", 101)]
    public void Category_Create_InvalidName_ReturnsFailure(string name, int? padTo = null)
    {
        if (padTo is not null)
            name = name.PadRight(padTo.Value, 'x');

        var result = Category.Create(Organization, name, null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.InvalidName");
    }

    [Fact]
    public void Category_Create_TooLongName_ReturnsFailure()
    {
        var tooLong = new string('a', TaxonomyName.MaxLength + 1);

        var result = Category.Create(Organization, tooLong, null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.InvalidName");
    }

    [Fact]
    public void Category_Create_TooLongDescription_ReturnsFailure()
    {
        var tooLong = new string('a', TaxonomyDescription.MaxLength + 1);

        var result = Category.Create(Organization, "Hardware", tooLong, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.InvalidDescription");
    }

    // ------------------------------------------------------------------ Rename

    [Fact]
    public void Category_Rename_ValidName_UpdatesNameAndRecalculatesNameKeyWithEvent()
    {
        var category = Category.Create(Organization, "Software", null, Clock).Value;
        category.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddHours(1));

        var result = category.Rename(" software ", laterClock);

        result.IsSuccess.Should().BeTrue();
        category.Name.Value.Should().Be("software");
        category.NameKey.Should().Be("SOFTWARE"); // recalculado
        category.UpdatedAt.Should().Be(laterClock.UtcNow);

        var updated = category.DomainEvents.OfType<CategoryUpdated>().Should().ContainSingle().Subject;
        updated.CategoryId.Should().Be(category.Id);
        updated.OccurredAt.Should().Be(laterClock.UtcNow);
        category.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Category_Rename_InvalidName_ReturnsFailureWithoutMutatingOrEmittingEvents()
    {
        var category = Category.Create(Organization, "Software", null, Clock).Value;
        category.ClearDomainEvents();
        var nameKeyBefore = category.NameKey;

        var result = category.Rename("   ", Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.InvalidName");
        category.NameKey.Should().Be(nameKeyBefore);
        category.UpdatedAt.Should().BeNull();
        category.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Category_Rename_InactiveCategory_IsAllowed()
    {
        // Regla de dominio 1: renombrar una entrada inactiva está permitido.
        var category = Category.Create(Organization, "Software", null, Clock).Value;
        category.Deactivate(Clock);
        category.ClearDomainEvents();

        var result = category.Rename("Middleware", Clock);

        result.IsSuccess.Should().BeTrue();
        category.IsActive.Should().BeFalse();
        category.NameKey.Should().Be("MIDDLEWARE");
        category.DomainEvents.OfType<CategoryUpdated>().Should().ContainSingle();
    }

    // ------------------------------------------------------------------ Description

    [Fact]
    public void Category_SetDescription_ValidValue_UpdatesWithEvent()
    {
        var category = Category.Create(Organization, "Hardware", null, Clock).Value;
        category.ClearDomainEvents();

        var result = category.SetDescription("  Equipamiento físico  ", Clock);

        result.IsSuccess.Should().BeTrue();
        category.Description!.Value.Should().Be("Equipamiento físico");
        category.UpdatedAt.Should().Be(Clock.UtcNow);
        category.DomainEvents.OfType<CategoryUpdated>().Should().ContainSingle();
        category.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Category_SetDescription_Null_ClearsDescription()
    {
        var category = Category.Create(Organization, "Hardware", "Equipamiento", Clock).Value;
        category.ClearDomainEvents();

        var result = category.SetDescription(null, Clock);

        result.IsSuccess.Should().BeTrue();
        category.Description.Should().BeNull();
        category.DomainEvents.OfType<CategoryUpdated>().Should().ContainSingle();
    }

    [Fact]
    public void Category_SetDescription_TooLong_ReturnsFailureWithoutMutatingOrEmittingEvents()
    {
        var category = Category.Create(Organization, "Hardware", null, Clock).Value;
        category.ClearDomainEvents();

        var result = category.SetDescription(new string('a', TaxonomyDescription.MaxLength + 1), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.InvalidDescription");
        category.Description.Should().BeNull();
        category.UpdatedAt.Should().BeNull();
        category.DomainEvents.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Deactivate / Reactivate

    [Fact]
    public void Category_Deactivate_ActiveCategory_SetsInactiveWithEvent()
    {
        var category = Category.Create(Organization, "Hardware", null, Clock).Value;
        category.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddMinutes(5));

        var result = category.Deactivate(laterClock);

        result.IsSuccess.Should().BeTrue();
        category.IsActive.Should().BeFalse(); // nada se borra: sigue existiendo (D2)
        category.UpdatedAt.Should().Be(laterClock.UtcNow);
        category.DomainEvents.OfType<CategoryUpdated>().Should().ContainSingle();
        category.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Category_Deactivate_AlreadyInactive_IsIdempotentNoOp()
    {
        var category = Category.Create(Organization, "Hardware", null, Clock).Value;
        category.Deactivate(Clock);
        category.ClearDomainEvents();
        var updatedAtBefore = category.UpdatedAt;

        var result = category.Deactivate(Clock);

        result.IsSuccess.Should().BeTrue();
        category.IsActive.Should().BeFalse();
        category.UpdatedAt.Should().Be(updatedAtBefore);
        category.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Category_Reactivate_InactiveCategory_SetsActiveWithEvent()
    {
        var category = Category.Create(Organization, "Hardware", null, Clock).Value;
        category.Deactivate(Clock);
        category.ClearDomainEvents();
        var laterClock = new TestClock(Clock.UtcNow.AddMinutes(10));

        var result = category.Reactivate(laterClock);

        result.IsSuccess.Should().BeTrue();
        category.IsActive.Should().BeTrue();
        category.UpdatedAt.Should().Be(laterClock.UtcNow);
        category.DomainEvents.OfType<CategoryUpdated>().Should().ContainSingle();
        category.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Category_Reactivate_AlreadyActive_IsIdempotentNoOp()
    {
        var category = Category.Create(Organization, "Hardware", null, Clock).Value;
        category.ClearDomainEvents();

        var result = category.Reactivate(Clock);

        result.IsSuccess.Should().BeTrue();
        category.IsActive.Should().BeTrue();
        category.UpdatedAt.Should().BeNull();
        category.DomainEvents.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ NameKey (unicidad)

    [Fact]
    public void Category_NameKey_SameNameDifferentCaseAndSpaces_IsEqual()
    {
        var a = Category.Create(Organization, "Software", null, Clock).Value;
        var b = Category.Create(Organization, "software ", null, Clock).Value;

        a.NameKey.Should().Be(b.NameKey);
    }
}
