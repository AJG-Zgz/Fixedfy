using Fixedfy.Application.Notification.Events;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// D2 (spec 009): IncidentCreated/IncidentAttachmentAdded → SOLO el asignado si existe (si no,
/// SKIP sin fila ni commit); el actor (creador/uploader) excluido por construcción cuando es él
/// mismo el asignado. IncidentCreated es el ÚNICO evento que estampa PayloadRef (reference).
/// </summary>
public class IncidentCreatedHandlerTests
{
    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeParticipantsLookup _lookup = new();
    private readonly FakeUnitOfWork _uow;

    public IncidentCreatedHandlerTests()
    {
        _uow = new FakeUnitOfWork(_repository.SaveChangesAsync);
    }

    private IncidentCreatedHandler CreateHandler() =>
        new(_repository, _lookup, _uow, FixedClock.Default);

    [Fact]
    public async Task Handle_CreationWithAssignee_NotifiesAssigneeWithReference()
    {
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000042");
        var @event = TestEvents.IncidentCreated(TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        var committed = _repository.Committed;
        committed.Should().ContainSingle();
        committed[0].RecipientUserId.Value.Should().Be(TestTenants.UserAgent);
        committed[0].Type.Should().Be(NotificationType.IncidentCreated);
        committed[0].Channel.Should().Be(NotificationChannel.InApp);
        committed[0].Status.Should().Be(NotificationStatus.Sent);
        committed[0].PayloadRef.Should().Be("INC-000042"); // único evento con reference (spec §5)
        committed[0].OrganizationId.Value.Should().Be(TestTenants.TenantA);
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_CreationWithoutAssignee_SkipsWithoutCommit()
    {
        // D2: sin asignado → skip; sin "buzón de la organización" en v1 (decisión documentada).
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, assigneeId: null, "INC-000001");
        var @event = TestEvents.IncidentCreated(TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CreationWithSelfAssignment_SkipsWithoutCommit()
    {
        // El actor (creador) es el propio asignado → excluido el actor causal.
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserAgent, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentCreated(TestTenants.TenantA, incidentId, TestTenants.UserAgent);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnresolvableIncident_SkipsWithoutCommit()
    {
        var incidentId = Guid.NewGuid();
        _lookup.SeedUnresolvable(TestTenants.TenantA, incidentId);
        var @event = TestEvents.IncidentCreated(TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }
}
