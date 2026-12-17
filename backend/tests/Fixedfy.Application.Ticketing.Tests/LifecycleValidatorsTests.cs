using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Validadores FluentValidation de los comandos del ciclo de vida (spec 007, §5: 400 de forma
/// ANTES de los handlers): catálogo kebab del target, XOR auto/assignee-id y límites del cuerpo
/// (1..5.000 tras recortar, réplica del VO <see cref="CommentBody"/>).
/// </summary>
public class LifecycleValidatorsTests
{
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid IncidentId = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");
    private static readonly Guid AssigneeId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private readonly TransitionIncidentCommandValidator _transition = new();
    private readonly AssignIncidentCommandValidator _assign = new();
    private readonly AddIncidentCommentCommandValidator _comment = new();

    // ------------------------------------------------------------------ Transition

    [Theory]
    [InlineData("open")]
    [InlineData("in-progress")]
    [InlineData("resolved")]
    [InlineData("closed")]
    public void Validate_TransitionKnownKebab_IsValid(string target)
    {
        _transition.Validate(new TransitionIncidentCommand(Actor, IncidentId, target))
            .IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Open")]        // PascalCase: el contrato es kebab-case exacto
    [InlineData("bogus")]
    [InlineData("in_progress")]
    [InlineData("OPEN")]
    public void Validate_TransitionUnknownTarget_IsInvalid(string target)
    {
        _transition.Validate(new TransitionIncidentCommand(Actor, IncidentId, target))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_TransitionEmptyIds_AreInvalid()
    {
        _transition.Validate(new TransitionIncidentCommand(Guid.Empty, IncidentId, "open"))
            .IsValid.Should().BeFalse();
        _transition.Validate(new TransitionIncidentCommand(Actor, Guid.Empty, "open"))
            .IsValid.Should().BeFalse();
    }

    // ------------------------------------------------------------------ Assign (XOR)

    [Fact]
    public void Validate_AssignManualWithAssignee_IsValid()
    {
        _assign.Validate(new AssignIncidentCommand(Actor, IncidentId, AssigneeId, Auto: false))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_AssignAutoWithoutAssignee_IsValid()
    {
        _assign.Validate(new AssignIncidentCommand(Actor, IncidentId, null, Auto: true))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_AssignAutoAndAssignee_IsInvalid()
    {
        _assign.Validate(new AssignIncidentCommand(Actor, IncidentId, AssigneeId, Auto: true))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_AssignNeitherAutoNorAssignee_IsInvalid()
    {
        _assign.Validate(new AssignIncidentCommand(Actor, IncidentId, null, Auto: false))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_AssignEmptyGuidPresent_PassesFormAndFailsLaterAtMembership()
    {
        // Guid.Empty PRESENTE pasa la forma (XOR); la validez de membresía (422 uniforme) la
        // resuelve el handler con el pool — no es un error de forma.
        _assign.Validate(new AssignIncidentCommand(Actor, IncidentId, Guid.Empty, Auto: false))
            .IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ Comment (1..5.000 tras recortar)

    [Fact]
    public void Validate_CommentWithinLimits_IsValid()
    {
        _comment.Validate(new AddIncidentCommentCommand(Actor, IncidentId, "Hola", IsInternal: false))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_CommentAtMaxLengthAfterTrim_IsValid()
    {
        // 4.998 caracteres + 2 de padding = 5.000 tras recortar: dentro del límite del VO.
        var body = new string('x', CommentBody.MaxLength - 2);
        _comment.Validate(new AddIncidentCommentCommand(Actor, IncidentId, "  " + body + "  ", IsInternal: false))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_CommentAboveLimitAfterTrim_IsInvalid()
    {
        var body = new string('x', CommentBody.MaxLength + 1);
        _comment.Validate(new AddIncidentCommentCommand(Actor, IncidentId, body, IsInternal: false))
            .IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_CommentWhitespaceOnly_IsInvalid(string? body)
    {
        _comment.Validate(new AddIncidentCommentCommand(Actor, IncidentId, body!, IsInternal: false))
            .IsValid.Should().BeFalse();
    }
}
