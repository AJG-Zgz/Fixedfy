using Fixedfy.Application.Notification.Events;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// US-2/D2 (spec 009): IncidentStateChanged a Resolved → creador + asignado (excluido el
/// actor, deduplicados); otras aristas (Open→InProgress, Resolved→Open…) NO notifican; el
/// creador se resuelve por <see cref="Fixedfy.Application.Notification.Ports.IIncidentParticipantsLookup"/>
/// (payload mínimo de 007); lookup sin resultado → skip best-effort.
/// </summary>
public class IncidentStateChangedHandlerTests
{
    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeParticipantsLookup _lookup = new();
    private readonly FakeUnitOfWork _uow;

    public IncidentStateChangedHandlerTests()
    {
        _uow = new FakeUnitOfWork(_repository.SaveChangesAsync);
    }

    private IncidentStateChangedHandler CreateHandler() =>
        new(_repository, _lookup, _uow, FixedClock.Default);

    [Fact]
    public async Task Handle_TransitionToResolved_NotifiesCreatorAndAssigneeExcludingActor()
    {
        // US-2: creador y asignado reciben UNA fila cada uno; el actor (el agente que resuelve)
        // queda excluido aunque sea uno de los candidatos.
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentStateChanged(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent, to: "Resolved");

        await CreateHandler().Handle(@event, default);

        var committed = _repository.Committed;
        committed.Should().HaveCount(1); // asignado == actor → excluido; solo el creador
        committed[0].RecipientUserId.Value.Should().Be(TestTenants.UserReporter);
        committed[0].Type.Should().Be(NotificationType.IncidentStateResolved);
        committed[0].Channel.Should().Be(NotificationChannel.InApp);
        committed[0].Status.Should().Be(NotificationStatus.Sent);
        committed[0].PayloadRef.Should().BeNull();
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_TransitionToResolvedByThirdParty_NotifiesBothParticipants()
    {
        // Un TenantAdmin resuelve: ni creador ni asignado son el actor → dos filas.
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentStateChanged(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent2, to: "Resolved");

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Select(notification => notification.RecipientUserId.Value)
            .Should().BeEquivalentTo([TestTenants.UserReporter, TestTenants.UserAgent]);
    }

    [Fact]
    public async Task Handle_TransitionToResolved_WithoutAssignee_NotifiesOnlyCreator()
    {
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, assigneeId: null, "INC-000001");
        var @event = TestEvents.IncidentStateChanged(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent2, to: "Resolved");

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().ContainSingle()
            .Which.RecipientUserId.Value.Should().Be(TestTenants.UserReporter);
    }

    [Fact]
    public async Task Handle_TransitionToResolvedByCreatorAndNoAssignee_SkipsWithoutCommit()
    {
        // El único candidato es el propio actor → sin notificación, sin commit.
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, assigneeId: null, "INC-000001");
        var @event = TestEvents.IncidentStateChanged(
            TestTenants.TenantA, incidentId, TestTenants.UserReporter, to: "Resolved");

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_TransitionToInProgress_IsOutsideD2PolicyAndSkips()
    {
        // Open→InProgress no está en la política D2 → sin notificación (decisión documentada).
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentStateChanged(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent, to: "InProgress");

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _lookup.Calls.Should().Be(0); // el lookup solo se consulta para aristas D2
    }

    [Fact]
    public async Task Handle_UnresolvableIncident_SkipsWithoutCommit()
    {
        // Incidencia purgada/ajena (no debería ocurrir post-commit): best-effort, skip.
        var incidentId = Guid.NewGuid();
        _lookup.SeedUnresolvable(TestTenants.TenantA, incidentId);
        var @event = TestEvents.IncidentStateChanged(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent, to: "Resolved");

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }
}
