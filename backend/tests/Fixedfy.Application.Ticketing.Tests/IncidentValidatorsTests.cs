using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Queries;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Validadores FluentValidation de forma para incidencias (AGENTS §13): la Api responde 400 ANTES
/// de llegar al handler. Los códigos de negocio (InvalidCategory/InvalidPriority/NotFound/
/// ReferenceConflict) NO viven aquí. La forma fina la re-valida el VO en Domain.
/// </summary>
public class IncidentValidatorsTests
{
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid CategoryId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly Guid PriorityId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    // ------------------------------------------------------------------ CreateIncident

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateIncidentValidator_BlankTitle_IsInvalid(string title)
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(new CreateIncidentCommand(Actor, title, "Desc", CategoryId, PriorityId));
        result.ShouldHaveValidationErrorFor(x => x.Title);
    }

    [Fact]
    public void CreateIncidentValidator_TitleTooLong_IsInvalid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, new string('x', 151), "Desc", CategoryId, PriorityId));
        result.ShouldHaveValidationErrorFor(x => x.Title);
    }

    [Fact]
    public void CreateIncidentValidator_TitleAtLimit_IsValid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, new string('x', 150), "Desc", CategoryId, PriorityId));
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateIncidentValidator_BlankDescription_IsInvalid(string description)
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(new CreateIncidentCommand(Actor, "Título", description, CategoryId, PriorityId));
        result.ShouldHaveValidationErrorFor(x => x.DescriptionMarkdown);
    }

    [Fact]
    public void CreateIncidentValidator_DescriptionTooLong_IsInvalid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, "Título", new string('x', 10_001), CategoryId, PriorityId));
        result.ShouldHaveValidationErrorFor(x => x.DescriptionMarkdown);
    }

    [Fact]
    public void CreateIncidentValidator_DescriptionAtLimit_IsValid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, "Título", new string('x', 10_000), CategoryId, PriorityId));
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void CreateIncidentValidator_EmptyCategoryId_IsInvalid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, "Título", "Desc", Guid.Empty, PriorityId));
        result.ShouldHaveValidationErrorFor(x => x.CategoryId);
    }

    [Fact]
    public void CreateIncidentValidator_EmptyPriorityId_IsInvalid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, "Título", "Desc", CategoryId, Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.PriorityId);
    }

    [Fact]
    public void CreateIncidentValidator_EmptyActor_IsInvalid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Guid.Empty, "Título", "Desc", CategoryId, PriorityId));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Fact]
    public void CreateIncidentValidator_ValidCommand_IsValid()
    {
        var validator = new CreateIncidentCommandValidator();
        var result = validator.TestValidate(
            new CreateIncidentCommand(Actor, "Impresora atascada", "No imprime", CategoryId, PriorityId));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ ListIncidents

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ListIncidentsValidator_PageBelowOne_IsInvalid(int page)
    {
        var validator = new ListIncidentsQueryValidator();
        var result = validator.TestValidate(new ListIncidentsQuery(Actor, page, 20));
        result.ShouldHaveValidationErrorFor(x => x.Page);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void ListIncidentsValidator_PageSizeOutOfRange_IsInvalid(int pageSize)
    {
        var validator = new ListIncidentsQueryValidator();
        var result = validator.TestValidate(new ListIncidentsQuery(Actor, 1, pageSize));
        result.ShouldHaveValidationErrorFor(x => x.PageSize);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 100)]
    [InlineData(7, 20)]
    public void ListIncidentsValidator_LimitsWithinRange_IsValid(int page, int pageSize)
    {
        var validator = new ListIncidentsQueryValidator();
        var result = validator.TestValidate(new ListIncidentsQuery(Actor, page, pageSize));
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void ListIncidentsValidator_DefaultsPageAndPageSize_AreValid()
    {
        // Defaults del contrato US-2 (1/20) ya presentes en el record.
        var query = new ListIncidentsQuery(Actor);
        query.Page.Should().Be(1);
        query.PageSize.Should().Be(20);

        var validator = new ListIncidentsQueryValidator();
        validator.TestValidate(query).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ListIncidentsValidator_EmptyActor_IsInvalid()
    {
        var validator = new ListIncidentsQueryValidator();
        var result = validator.TestValidate(new ListIncidentsQuery(Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    // ------------------------------------------------------------------ GetIncident

    [Fact]
    public void GetIncidentValidator_EmptyIncidentId_IsInvalid()
    {
        var validator = new GetIncidentQueryValidator();
        var result = validator.TestValidate(new GetIncidentQuery(Actor, Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.IncidentId);
    }

    [Fact]
    public void GetIncidentValidator_EmptyActor_IsInvalid()
    {
        var validator = new GetIncidentQueryValidator();
        var result = validator.TestValidate(new GetIncidentQuery(Guid.Empty, Guid.NewGuid()));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Fact]
    public void GetIncidentValidator_ValidQuery_IsValid()
    {
        var validator = new GetIncidentQueryValidator();
        var result = validator.TestValidate(new GetIncidentQuery(Actor, Guid.NewGuid()));
        result.IsValid.Should().BeTrue();
    }
}
