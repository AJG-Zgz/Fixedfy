using Fixedfy.Application.Ticketing.Behaviors;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Auditoría transversal de los casos de uso del ciclo de vida (spec 007, §10 y D4): acciones
/// <c>IncidentStateChanged</c> (diff {from,to}), <c>IncidentAssigned</c> (diff {assigned-to}) y
/// <c>IncidentCommented</c> (SIN el body — solo longitud + marca interna), variantes Failed con
/// failureReason forense. El timeline del detalle (D4) es la PROYECCIÓN de estas entradas.
/// </summary>
public class IncidentLifecycleAuditingTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly RecordingIncidentAuditLogger _audit = new();

    private IncidentAuditingBehavior<TRequest, TResponse> Behavior<TRequest, TResponse>()
        where TRequest : notnull =>
        new(_audit, _tenant, _clock);

    [Fact]
    public async Task Handle_TransitionSucceeded_WritesStateChangedAuditWithFromTo()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        var transitioned = new IncidentTransitioned(
            TestIncidents.InStatus(incident, IncidentStatus.InProgress, Now), "Open");
        var command = new TransitionIncidentCommand(Actor, incident.Id.Value, "in-progress");

        await Behavior<TransitionIncidentCommand, Result<IncidentTransitioned>>()
            .Handle(command, () => Task.FromResult(Result.Success(transitioned)), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentStateChanged");
        entry.Entity.Should().Be("Incident");
        entry.EntityId.Should().Be(incident.Id.Value.ToString());
        entry.TenantId.Should().Be(TestTenants.TenantA);
        entry.ActorId.Should().Be(Actor);
        entry.OccurredAt.Should().Be(Now);
        entry.Diff.Should().Contain("\"from\":\"Open\"");
        entry.Diff.Should().Contain("\"to\":\"InProgress\"");
    }

    [Fact]
    public async Task Handle_TransitionFailed_WritesFailedAuditWithReasonWithoutEntityId()
    {
        var command = new TransitionIncidentCommand(Actor, Guid.NewGuid(), "closed");
        var response = Result.Failure<IncidentTransitioned>(new Error("Incident.InvalidTransition", "no permitido"));

        await Behavior<TransitionIncidentCommand, Result<IncidentTransitioned>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentTransitionFailed");
        entry.EntityId.Should().BeNull(); // nada se aplicó (patrón forense de 006)
        entry.Diff.Should().Contain("Incident.InvalidTransition"); // failureReason
        entry.Diff.Should().Contain("closed"); // target del intento
    }

    [Fact]
    public async Task Handle_AssignSucceeded_WritesAssignedAuditWithAssigneeIdOnly()
    {
        var incident = TestIncidents.WithAssignee(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), Actor, Now);
        var command = new AssignIncidentCommand(Actor, incident.Id.Value, Actor, Auto: false);

        await Behavior<AssignIncidentCommand, Result<Incident>>()
            .Handle(command, () => Task.FromResult(Result.Success(incident)), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentAssigned");
        entry.EntityId.Should().Be(incident.Id.Value.ToString());
        entry.Diff.Should().Contain($"\"assignedTo\":\"{Actor}\""); // SOLO ids (D8: sin emails)
        entry.Diff.Should().NotContain("@");                        // sin PII
    }

    [Fact]
    public async Task Handle_AssignFailed_WritesFailedAuditWithReason()
    {
        var incidentId = Guid.NewGuid();
        var command = new AssignIncidentCommand(Actor, incidentId, null, Auto: true);
        var response = Result.Failure<Incident>(new Error("Incident.EmptyAgentPool", "sin Agents"));

        await Behavior<AssignIncidentCommand, Result<Incident>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentAssignFailed");
        entry.EntityId.Should().BeNull();
        entry.Diff.Should().Contain("Incident.EmptyAgentPool");
        entry.Diff.Should().Contain("true"); // el intento fue auto
    }

    [Fact]
    public async Task Handle_CommentSucceeded_WritesCommentedAuditWithoutBody()
    {
        // §10: el diff lleva SOLO longitud + marca interna + id de comentario — JAMÁS el body
        // (PII/contenido libre); el entityId es el INCIDENTE (el timeline D4 es por incidente).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        var comment = TestIncidents.WithComment(incident, Actor, "Texto privado que no se audita", isInternal: true, Now)
            .Comments.Single();
        var command = new AddIncidentCommentCommand(Actor, incident.Id.Value, "Texto privado que no se audita", IsInternal: true);

        await Behavior<AddIncidentCommentCommand, Result<IncidentComment>>()
            .Handle(command, () => Task.FromResult(Result.Success(comment)), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentCommented");
        entry.EntityId.Should().Be(incident.Id.Value.ToString()); // por incidente (D4), no por comentario
        entry.Diff.Should().Contain(comment.Id.Value.ToString());
        entry.Diff.Should().Contain("\"isInternal\":true");
        entry.Diff.Should().Contain("\"bodyLength\":30");
        entry.Diff.Should().NotContain("Texto privado"); // el body jamás viaja al diff
    }

    [Fact]
    public async Task Handle_CommentFailed_WritesFailedAuditWithReason()
    {
        var command = new AddIncidentCommentCommand(Actor, Guid.NewGuid(), "Hola", IsInternal: false);
        var response = Result.Failure<IncidentComment>(new Error("Incident.InvalidTransition", "cerrada"));

        await Behavior<AddIncidentCommentCommand, Result<IncidentComment>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentCommentFailed");
        entry.EntityId.Should().BeNull();
        entry.Diff.Should().Contain("Incident.InvalidTransition");
        entry.Diff.Should().NotContain("Hola"); // sin PII en el diff del intento fallido tampoco
    }
}
