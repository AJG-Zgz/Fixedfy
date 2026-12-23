using Fixedfy.Application.Notification.Events;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// US-2/D2 (spec 009): IncidentCommented → creador + asignado, excluido el AUTOR; deduplicados;
/// sin cuerpo ni reference en la fila (sin PII); lookup sin resultado → skip.
/// </summary>
public class IncidentCommentedHandlerTests
{
    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeParticipantsLookup _lookup = new();
    private readonly FakeUnitOfWork _uow;

    public IncidentCommentedHandlerTests()
    {
        _uow = new FakeUnitOfWork(_repository.SaveChangesAsync);
    }

    private IncidentCommentedHandler CreateHandler() =>
        new(_repository, _lookup, _uow, FixedClock.Default);

    [Fact]
    public async Task Handle_CommentByReporter_NotifiesAssigneeExcludingAuthor()
    {
        // El autor (Reporter == creador) queda excluido; solo el asignado recibe la fila.
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentCommented(TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        var committed = _repository.Committed;
        committed.Should().ContainSingle()
            .Which.Should().Match<Domain.Notification.Notification>(notification =>
                notification.RecipientUserId.Value == TestTenants.UserAgent
                && notification.Type == NotificationType.IncidentCommented
                && notification.Status == NotificationStatus.Sent
                && notification.PayloadRef == null); // sin cuerpo ni reference: sin PII
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_CommentByThirdParty_NotifiesCreatorAndAssignee()
    {
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentCommented(TestTenants.TenantA, incidentId, TestTenants.UserAgent2);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Select(notification => notification.RecipientUserId.Value)
            .Should().BeEquivalentTo([TestTenants.UserReporter, TestTenants.UserAgent]);
    }

    [Fact]
    public async Task Handle_InternalComment_KeepsLiteralD2Recipients()
    {
        // Decisión documentada: la marca is-internal NO cambia destinatarios en v1 (D2 literal).
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, TestTenants.UserAgent, "INC-000001");
        var @event = TestEvents.IncidentCommented(
            TestTenants.TenantA, incidentId, TestTenants.UserAgent2, isInternal: true);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().HaveCount(2);
    }

    [Fact]
    public async Task Handle_CommentByCreatorWithNoAssignee_SkipsWithoutCommit()
    {
        var incidentId = Guid.NewGuid();
        _lookup.Seed(TestTenants.TenantA, incidentId, TestTenants.UserReporter, assigneeId: null, "INC-000001");
        var @event = TestEvents.IncidentCommented(TestTenants.TenantA, incidentId, TestTenants.UserReporter);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnresolvableIncident_SkipsWithoutCommit()
    {
        var incidentId = Guid.NewGuid();
        _lookup.SeedUnresolvable(TestTenants.TenantA, incidentId);
        var @event = TestEvents.IncidentCommented(TestTenants.TenantA, incidentId, TestTenants.UserAgent);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }
}
