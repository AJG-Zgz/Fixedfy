using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Queries;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Validadores FluentValidation de forma (AGENTS §13): la Api responde 400 ANTES de llegar al
/// handler. Los códigos de negocio (DuplicateName/LimitExceeded/NotFound) NO viven aquí.
/// </summary>
public class ValidatorsTests
{
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    // ------------------------------------------------------------------ CreateCategory

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateCategoryValidator_EmptyName_IsInvalid(string name)
    {
        var validator = new CreateCategoryCommandValidator();
        var result = validator.TestValidate(new CreateCategoryCommand(Actor, name, null));
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Fact]
    public void CreateCategoryValidator_NameTooLong_IsInvalid()
    {
        var validator = new CreateCategoryCommandValidator();
        var result = validator.TestValidate(new CreateCategoryCommand(Actor, new string('x', 101), null));
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Fact]
    public void CreateCategoryValidator_DescriptionTooLong_IsInvalid()
    {
        var validator = new CreateCategoryCommandValidator();
        var result = validator.TestValidate(new CreateCategoryCommand(Actor, "Software", new string('x', 501)));
        result.ShouldHaveValidationErrorFor(x => x.Description);
    }

    [Fact]
    public void CreateCategoryValidator_EmptyActor_IsInvalid()
    {
        var validator = new CreateCategoryCommandValidator();
        var result = validator.TestValidate(new CreateCategoryCommand(Guid.Empty, "Software", null));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Fact]
    public void CreateCategoryValidator_ValidCommand_IsValid()
    {
        var validator = new CreateCategoryCommandValidator();
        var result = validator.TestValidate(new CreateCategoryCommand(Actor, "Software", "Herramientas"));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ CreatePriority

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-5)]
    public void CreatePriorityValidator_SortOrderOutOfRange_IsInvalid(int sortOrder)
    {
        var validator = new CreatePriorityCommandValidator();
        var result = validator.TestValidate(new CreatePriorityCommand(Actor, "Urgente", sortOrder));
        result.ShouldHaveValidationErrorFor(x => x.SortOrder);
    }

    [Fact]
    public void CreatePriorityValidator_EmptyName_IsInvalid()
    {
        var validator = new CreatePriorityCommandValidator();
        var result = validator.TestValidate(new CreatePriorityCommand(Actor, "", 1));
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Fact]
    public void CreatePriorityValidator_ValidCommand_IsValid()
    {
        var validator = new CreatePriorityCommandValidator();
        var result = validator.TestValidate(new CreatePriorityCommand(Actor, "Urgente", 100));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ UpdateCategory

    [Fact]
    public void UpdateCategoryValidator_PatchWithoutFields_IsInvalid()
    {
        // US-4: cuerpo vacío o sin campos aplicables ⇒ 400.
        var validator = new UpdateCategoryCommandValidator();
        var result = validator.TestValidate(
            new UpdateCategoryCommand(Actor, Guid.NewGuid(), Name: null, Description: null, IsActive: null));
        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdateCategoryValidator_BlankName_IsInvalid(string name)
    {
        var validator = new UpdateCategoryCommandValidator();
        var result = validator.TestValidate(
            new UpdateCategoryCommand(Actor, Guid.NewGuid(), Name: name, Description: null, IsActive: null));
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Fact]
    public void UpdateCategoryValidator_NameTooLong_IsInvalid()
    {
        var validator = new UpdateCategoryCommandValidator();
        var result = validator.TestValidate(
            new UpdateCategoryCommand(Actor, Guid.NewGuid(), Name: new string('x', 101), Description: null, IsActive: null));
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Fact]
    public void UpdateCategoryValidator_OnlyIsActive_IsValid()
    {
        var validator = new UpdateCategoryCommandValidator();
        var result = validator.TestValidate(
            new UpdateCategoryCommand(Actor, Guid.NewGuid(), Name: null, Description: null, IsActive: false));
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void UpdateCategoryValidator_EmptyDescriptionToClear_IsValid()
    {
        // "" (limpiar descripción) es una petición PATCH válida.
        var validator = new UpdateCategoryCommandValidator();
        var result = validator.TestValidate(
            new UpdateCategoryCommand(Actor, Guid.NewGuid(), Name: null, Description: "", IsActive: null));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ UpdatePriority

    [Fact]
    public void UpdatePriorityValidator_PatchWithoutFields_IsInvalid()
    {
        var validator = new UpdatePriorityCommandValidator();
        var result = validator.TestValidate(
            new UpdatePriorityCommand(Actor, Guid.NewGuid(), Name: null, SortOrder: null, IsActive: null));
        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void UpdatePriorityValidator_SortOrderOutOfRange_IsInvalid(int sortOrder)
    {
        var validator = new UpdatePriorityCommandValidator();
        var result = validator.TestValidate(
            new UpdatePriorityCommand(Actor, Guid.NewGuid(), Name: null, SortOrder: sortOrder, IsActive: null));
        result.ShouldHaveValidationErrorFor(x => x.SortOrder);
    }

    [Fact]
    public void UpdatePriorityValidator_OnlyName_IsValid()
    {
        var validator = new UpdatePriorityCommandValidator();
        var result = validator.TestValidate(
            new UpdatePriorityCommand(Actor, Guid.NewGuid(), Name: "Alta", SortOrder: null, IsActive: null));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ Queries

    [Fact]
    public void ListCategoriesValidator_EmptyActor_IsInvalid()
    {
        var validator = new ListCategoriesQueryValidator();
        var result = validator.TestValidate(new ListCategoriesQuery(Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Fact]
    public void ListPrioritiesValidator_EmptyActor_IsInvalid()
    {
        var validator = new ListPrioritiesQueryValidator();
        var result = validator.TestValidate(new ListPrioritiesQuery(Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }
}
