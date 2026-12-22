using Fixedfy.Application.Notification.Queries;
using Fixedfy.Application.Notification.Tests.Support;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;

namespace Fixedfy.Application.Notification.Tests;

/// <summary>
/// US-4/US-5 (spec 009): feed paginado (orden OccurredAt DESC, filtro unread), badge de
/// no-leídas, aislamiento cross-tenant y CROSS-USER (solo las propias), y error uniforme sin
/// tenant resuelto. Las filas se SIEMBRAN directamente (el repos en memoria reproduce el
/// filtro tenant+ownership+in-app de T2).
/// </summary>
public class ListNotificationsTests
{
    private static readonly DateTimeOffset Earlier = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly InMemoryNotificationRepository _repository = new();
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);

    private ListNotificationsQueryHandler CreateHandler() => new(_repository, _tenant);

    private GetUnreadCountQueryHandler CreateCountHandler() => new(_repository, _tenant);

    private static NotificationAggregate InApp(
        Guid recipient, bool read, DateTimeOffset occurredAt, Guid? tenant = null)
    {
        var notification = NotificationAggregate.ForIncidentCreated(
            NotificationId.From(Guid.NewGuid()),
            OrganizationId.From(tenant ?? TestTenants.TenantA),
            UserId.From(recipient),
            Guid.NewGuid(),
            "INC-000001",
            occurredAt,
            FixedClock.Default);

        if (read)
        {
            notification.MarkRead(Later);
        }

        return notification;
    }

    [Fact]
    public async Task Handle_FeedOrderedByOccurredAtDescending()
    {
        // El repo no promete orden (dual-BD): Application ordena OccurredAt DESC.
        _repository.SeedCommitted([
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier),
            InApp(TestTenants.UserAgent, read: false, occurredAt: Later),
        ]);

        var result = await CreateHandler().Handle(
            new ListNotificationsQuery(TestTenants.UserAgent, Unread: null, Page: 1, PageSize: 20), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(2);
        result.Value.Items.Should().HaveCount(2);
        result.Value.Items[0].OccurredAt.Should().Be(Later); // más nueva primero
        result.Value.Items[1].OccurredAt.Should().Be(Earlier);
    }

    [Fact]
    public async Task Handle_UnreadFilter_ReturnsOnlyUnreadRowsWithMatchingTotal()
    {
        _repository.SeedCommitted([
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier),
            InApp(TestTenants.UserAgent, read: true, occurredAt: Earlier),
        ]);

        var result = await CreateHandler().Handle(
            new ListNotificationsQuery(TestTenants.UserAgent, Unread: true, Page: 1, PageSize: 20), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(1); // el total respeta el MISMO filtro (X-Total-Count)
        result.Value.Items.Should().ContainSingle().Which.ReadAt.Should().BeNull();
    }

    [Fact]
    public async Task Handle_ReadModelWithoutUnreadFilter_ReturnsWholeFeed()
    {
        _repository.SeedCommitted([
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier),
            InApp(TestTenants.UserAgent, read: true, occurredAt: Earlier),
        ]);

        var result = await CreateHandler().Handle(
            new ListNotificationsQuery(TestTenants.UserAgent, Unread: null, Page: 1, PageSize: 20), default);

        result.Value.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task Handle_CrossUserIsolation_ReturnsOnlyOwnNotifications()
    {
        // US-4/US-5: las notificaciones de OTRO usuario del MISMO tenant son invisibles.
        _repository.SeedCommitted([
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier),
            InApp(TestTenants.UserAgent2, read: false, occurredAt: Earlier),
        ]);

        var result = await CreateHandler().Handle(
            new ListNotificationsQuery(TestTenants.UserAgent, Unread: null, Page: 1, PageSize: 20), default);

        result.Value.TotalCount.Should().Be(1);
        result.Value.Items.Should().ContainSingle().Which.Type.Should().Be(NotificationType.IncidentCreated);
    }

    [Fact]
    public async Task Handle_CrossTenantIsolation_ReturnsOnlyOwnTenant()
    {
        // US-5: el tenant SIEMPRE del contexto (fake), jamás de la petición.
        _repository.SeedCommitted([
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier),
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier, tenant: TestTenants.TenantB),
        ]);

        var result = await CreateHandler().Handle(
            new ListNotificationsQuery(TestTenants.UserAgent, Unread: null, Page: 1, PageSize: 20), default);

        result.Value.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task Handle_MissingTenantContext_FailsAsNoTenantContext()
    {
        var result = await new ListNotificationsQueryHandler(_repository, new FakeTenantContext(null))
            .Handle(new ListNotificationsQuery(TestTenants.UserAgent), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.NoTenantContext");
    }

    [Fact]
    public async Task Handle_UnreadCount_CountsOwnInAppUnreadOnly()
    {
        // Badge US-4: cuenta NO-leídas del PROPIO usuario (in-app).
        _repository.SeedCommitted([
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier),
            InApp(TestTenants.UserAgent, read: true, occurredAt: Earlier),
            InApp(TestTenants.UserAgent2, read: false, occurredAt: Earlier), // otro usuario
            InApp(TestTenants.UserAgent, read: false, occurredAt: Earlier, tenant: TestTenants.TenantB), // otro tenant
        ]);

        var result = await CreateCountHandler().Handle(new GetUnreadCountQuery(TestTenants.UserAgent), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Count.Should().Be(1);
    }

    [Fact]
    public async Task Handle_UnreadCount_MissingTenantContext_FailsAsNoTenantContext()
    {
        var result = await new GetUnreadCountQueryHandler(_repository, new FakeTenantContext(null))
            .Handle(new GetUnreadCountQuery(TestTenants.UserAgent), default);

        result.Error.Code.Should().Be("Notification.NoTenantContext");
    }
}
