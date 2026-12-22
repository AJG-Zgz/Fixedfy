using Fixedfy.Application.Notification.Events;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// D2 (spec 009): IncidentAttachmentAdded → SOLO el asignado si existe (si no, SKIP); el actor
/// (uploader) excluido por construcción; sin nombre de fichero en la fila (sin PII — el evento
/// tampoco lo lleva).
/// </summary>
public class IncidentAttachmentAddedHandlerTests
{
    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeParticipantsLookup _lookup = new();
    private readonly FakeUnitOfWork _uow;

    public IncidentAttachmentAddedHandlerTests()
    {
        _uow = new FakeUnitOfWork(_repository.SaveChangesAsync);
    }

    private IncidentAttachmentAddedHandler CreateHandler() =>
        new(_repository, _lookup, _uow, FixedClock.Default);

    [Fact]
    public async Task Handle_UploadWithAssignee_NotifiesAssigneeWithoutPayloadRef()
    {
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentAttachmentAdded(
            TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        var committed = _repository.Committed;
        committed.Should().ContainSingle();
        committed[0].RecipientUserId.Value.Should().Be(TestTenants.UserAgent);
        committed[0].Type.Should().Be(NotificationType.IncidentAttachmentAdded);
        committed[0].Status.Should().Be(NotificationStatus.Sent);
        committed[0].PayloadRef.Should().BeNull(); // sin nombre de fichero: sin PII
        committed[0].IncidentId.Should().Be(incidentId);
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_UploadWithoutAssignee_SkipsWithoutCommit()
    {
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, assigneeId: null, "INC-000001");
        var @event = TestEvents.IncidentAttachmentAdded(
            TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UploadByAssignee_SkipsWithoutCommit()
    {
        // El uploader es el propio asignado → excluido el actor causal.
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentAttachmentAdded(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnresolvableIncident_SkipsWithoutCommit()
    {
        var incidentId = Guid.NewGuid();
        _lookup.SeedUnresolvable(TestTenants.TenantA, incidentId);
        var @event = TestEvents.IncidentAttachmentAdded(
            TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }
}
