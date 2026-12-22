using Fixedfy.Application.Notification.Events;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// US-1/D2 (spec 009): IncidentAssigned → in-app + email al asignado, excluido el actor
/// (self-assignment no notifica); commit único por el UoW (patrón 016); la fila email nace
/// Pending para T2.
/// </summary>
public class IncidentAssignedHandlerTests
{
    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeUnitOfWork _uow;

    public IncidentAssignedHandlerTests()
    {
        _uow = new FakeUnitOfWork(_repository.SaveChangesAsync);
    }

    private IncidentAssignedHandler CreateHandler() =>
        new(_repository, _uow, FixedClock.Default);

    [Fact]
    public async Task Handle_AssignmentByOtherUser_CreatesInAppSentAndEmailPending()
    {
        // US-1: 1 Notification in-app Pending→Sent para el asignado + la cola de email de T2.
        var @event = TestEvents.IncidentAssigned(
            TestTenants.TenantA, Guid.NewGuid(), TestTenants.UserReporter, TestTenants.UserAgent);

        await CreateHandler().Handle(@event, default);

        var committed = _repository.Committed;
        committed.Should().HaveCount(2);

        var inApp = committed.Single(notification => notification.Channel == NotificationChannel.InApp);
        inApp.RecipientUserId.Value.Should().Be(TestTenants.UserAgent);
        inApp.Type.Should().Be(NotificationType.IncidentAssigned);
        inApp.Status.Should().Be(NotificationStatus.Sent); // nace entregada (decisión T1)
        inApp.SentAt.Should().Be(FixedClock.Default.UtcNow);
        inApp.OrganizationId.Value.Should().Be(TestTenants.TenantA);
        inApp.IncidentId.Should().Be(@event.IncidentId.Value);
        inApp.PayloadRef.Should().BeNull(); // Assigned no lleva reference (spec §5)

        var email = committed.Single(notification => notification.Channel == NotificationChannel.Email);
        email.RecipientUserId.Value.Should().Be(TestTenants.UserAgent);
        email.Type.Should().Be(NotificationType.IncidentAssigned);
        email.Status.Should().Be(NotificationStatus.Pending); // la entrega la materializa T2
        email.SentAt.Should().BeNull();

        _uow.CommitCalls.Should().Be(1); // commit único del caso de uso
    }

    [Fact]
    public async Task Handle_SelfAssignment_SkipsWithoutCommit()
    {
        // D2: excluido siempre el actor causal — el creador que se auto-asigna no se notifica.
        var @event = TestEvents.IncidentAssigned(
            TestTenants.TenantA, Guid.NewGuid(), TestTenants.UserAgent, TestTenants.UserAgent);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_TenantScopedRows_KeepEventOrganization()
    {
        // El OrganizationId de la fila viene del EVENTO (fuente del hecho), jamás del cliente.
        var @event = TestEvents.IncidentAssigned(
            TestTenants.TenantB, Guid.NewGuid(), TestTenants.UserReporter, TestTenants.UserAgent);

        await CreateHandler().Handle(@event, default);

        _repository.Committed.Should().OnlyContain(notification =>
            notification.OrganizationId.Value == TestTenants.TenantB);
    }
}
