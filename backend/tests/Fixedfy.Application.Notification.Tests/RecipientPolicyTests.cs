using Fixedfy.Application.Notification.Tests.Support;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// Política de destinatarios (D2, spec 009 §5) como funciones puras: exclusión del actor
/// causal, deduplicación creador/asignado, skip sin asignado y defensa ante Guids vacíos.
/// </summary>
public class RecipientPolicyTests
{
    private static readonly Guid Actor = TestTenants.UserReporter;
    private static readonly Guid Creator = TestTenants.UserReporter;
    private static readonly Guid Assignee = TestTenants.UserAgent;

    // ------------------------------------------------------------------
    // Assigned (US-1).
    // ------------------------------------------------------------------

    [Fact]
    public void ForAssigned_NormalAssignment_ReturnsAssignee()
    {
        Fixedfy.Application.Notification.RecipientPolicy.ForAssigned(Actor, Assignee)
            .Should().BeEquivalentTo([Assignee]);
    }

    [Fact]
    public void ForAssigned_SelfAssignment_ReturnsEmpty()
    {
        // D2: excluido siempre el actor causal.
        Fixedfy.Application.Notification.RecipientPolicy.ForAssigned(Assignee, Assignee)
            .Should().BeEmpty();
    }

    [Fact]
    public void ForAssigned_EmptyAssignee_ReturnsEmpty()
    {
        Fixedfy.Application.Notification.RecipientPolicy.ForAssigned(Actor, Guid.Empty)
            .Should().BeEmpty();
    }

    // ------------------------------------------------------------------
    // StateChanged / Commented (US-2).
    // ------------------------------------------------------------------

    [Fact]
    public void ForParticipants_DistinctCandidates_ReturnsBothExcludingActor()
    {
        var recipients = Fixedfy.Application.Notification.RecipientPolicy.ForParticipants(
            TestTenants.UserAgent2, Creator, Assignee);

        recipients.Should().BeEquivalentTo([Creator, Assignee]);
    }

    [Fact]
    public void ForParticipants_ActorIsAssignee_ReturnsOnlyCreator()
    {
        var recipients = Fixedfy.Application.Notification.RecipientPolicy.ForParticipants(
            Assignee, Creator, Assignee);

        recipients.Should().BeEquivalentTo([Creator]);
    }

    [Fact]
    public void ForParticipants_CreatorEqualsAssignee_DeduplicatesToSingleRecipient()
    {
        var recipients = Fixedfy.Application.Notification.RecipientPolicy.ForParticipants(
            TestTenants.UserAgent2, Creator, Creator);

        recipients.Should().BeEquivalentTo([Creator]);
    }

    [Fact]
    public void ForParticipants_WithoutAssignee_ReturnsOnlyCreator()
    {
        var recipients = Fixedfy.Application.Notification.RecipientPolicy.ForParticipants(
            TestTenants.UserAgent2, Creator, null);

        recipients.Should().BeEquivalentTo([Creator]);
    }

    [Fact]
    public void ForParticipants_AllCandidatesAreActor_ReturnsEmpty()
    {
        var recipients = Fixedfy.Application.Notification.RecipientPolicy.ForParticipants(
            Creator, Creator, null);

        recipients.Should().BeEmpty();
    }

    [Fact]
    public void ForParticipants_EmptyGuidCandidates_AreDropped()
    {
        var recipients = Fixedfy.Application.Notification.RecipientPolicy.ForParticipants(
            TestTenants.UserAgent2, Guid.Empty, Assignee);

        recipients.Should().BeEquivalentTo([Assignee]);
    }

    // ------------------------------------------------------------------
    // Created / AttachmentAdded (D2: solo asignado).
    // ------------------------------------------------------------------

    [Fact]
    public void ForAssigneeOnly_WithAssignee_ReturnsAssignee()
    {
        Fixedfy.Application.Notification.RecipientPolicy.ForAssigneeOnly(Actor, Assignee)
            .Should().BeEquivalentTo([Assignee]);
    }

    [Fact]
    public void ForAssigneeOnly_WithoutAssignee_ReturnsEmpty()
    {
        Fixedfy.Application.Notification.RecipientPolicy.ForAssigneeOnly(Actor, null)
            .Should().BeEmpty();
    }

    [Fact]
    public void ForAssigneeOnly_AssigneeIsActor_ReturnsEmpty()
    {
        Fixedfy.Application.Notification.RecipientPolicy.ForAssigneeOnly(Assignee, Assignee)
            .Should().BeEmpty();
    }
}
