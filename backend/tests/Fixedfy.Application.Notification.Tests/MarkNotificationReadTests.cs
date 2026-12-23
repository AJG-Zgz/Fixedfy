using Fixedfy.Application.Notification.Commands;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// US-4 (spec 009): marca de lectura del feed — idempotente ("ya leída → 204"), 404 uniforme
/// para inexistente/cross-tenant/AJENA (sin oráculo), regla de máquina en Domain (email
/// Pending → invalid transition, T3 → 409), commit vía UoW (patrón 016).
/// </summary>
public class MarkNotificationReadTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly FakeUnitOfWork _uow;

    public MarkNotificationReadTests()
    {
        _uow = new FakeUnitOfWork(_repository.SaveChangesAsync);
    }

    private MarkNotificationReadCommandHandler CreateHandler() =>
        new(_repository, _tenant, _uow, FixedClock.Default);

    private static NotificationAggregate SeedInApp(Guid recipient) => NotificationAggregate.ForIncidentAssignedInApp(
        NotificationId.From(Guid.NewGuid()),
        OrganizationId.From(TestTenants.TenantA),
        UserId.From(recipient),
        Guid.NewGuid(),
        Now,
        FixedClock.Default);

    [Fact]
    public async Task Handle_OwnUnreadNotification_MarksReadAndCommits()
    {
        var notification = SeedInApp(TestTenants.UserAgent);
        _repository.SeedCommitted([notification]);

        var result = await CreateHandler().Handle(
            new MarkNotificationReadCommand(TestTenants.UserAgent, notification.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        notification.ReadAt.Should().Be(FixedClock.Default.UtcNow);
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_AlreadyRead_IsIdempotentSuccess()
    {
        // "ya leída → 204": segunda llamada exitosa sin mutar la marca original.
        var notification = SeedInApp(TestTenants.UserAgent);
        notification.MarkRead(Now);
        _repository.SeedCommitted([notification]);

        var result = await CreateHandler().Handle(
            new MarkNotificationReadCommand(TestTenants.UserAgent, notification.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        notification.ReadAt.Should().Be(Now); // la PRIMERA marca se conserva
        _uow.CommitCalls.Should().Be(1); // save no-op uniforme (decisión documentada)
    }

    [Fact]
    public async Task Handle_ForeignNotification_ReturnsUniformNotFound()
    {
        // US-4/US-5: la notificación de OTRO usuario es indistinguible de una inexistente (404,
        // sin oráculo cross-user).
        var foreign = SeedInApp(TestTenants.UserAgent2);
        _repository.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(
            new MarkNotificationReadCommand(TestTenants.UserAgent, foreign.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.NotFound");
        foreign.ReadAt.Should().BeNull();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnknownNotification_ReturnsUniformNotFound()
    {
        var result = await CreateHandler().Handle(
            new MarkNotificationReadCommand(TestTenants.UserAgent, Guid.NewGuid()), default);

        result.Error.Code.Should().Be("Notification.NotFound");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CrossTenantNotification_ReturnsUniformNotFound()
    {
        // Sembrada en TenantB: la lookup es tenant-scoped → 404 igual que inexistente.
        var foreign = NotificationAggregate.ForIncidentAssignedInApp(
            NotificationId.From(Guid.NewGuid()),
            OrganizationId.From(TestTenants.TenantB),
            UserId.From(TestTenants.UserAgent),
            Guid.NewGuid(),
            Now,
            FixedClock.Default);
        _repository.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(
            new MarkNotificationReadCommand(TestTenants.UserAgent, foreign.Id.Value), default);

        result.Error.Code.Should().Be("Notification.NotFound");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_PendingEmail_ReturnsInvalidTransitionFromDomain()
    {
        // El email Pending no participa del feed: Domain rechaza (T3 → 409 por código).
        var email = NotificationAggregate.ForIncidentAssignedEmail(
            NotificationId.From(Guid.NewGuid()),
            OrganizationId.From(TestTenants.TenantA),
            UserId.From(TestTenants.UserAgent),
            Guid.NewGuid(),
            Now,
            FixedClock.Default);
        _repository.SeedCommitted([email]);

        var result = await CreateHandler().Handle(
            new MarkNotificationReadCommand(TestTenants.UserAgent, email.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
        email.ReadAt.Should().BeNull();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_MissingTenantContext_FailsAsNoTenantContext()
    {
        var result = await new MarkNotificationReadCommandHandler(
                _repository, new FakeTenantContext(null), _uow, FixedClock.Default)
            .Handle(new MarkNotificationReadCommand(TestTenants.UserAgent, Guid.NewGuid()), default);

        result.Error.Code.Should().Be("Notification.NoTenantContext");
    }
}
