using Fixedfy.Application.Notification.Ports;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;
using NotificationChannel = Fixedfy.Domain.Notification.ValueObjects.NotificationChannel;
using NotificationId = Fixedfy.Domain.Notification.ValueObjects.NotificationId;
using NotificationOrganizationId = Fixedfy.Domain.Notification.ValueObjects.OrganizationId;
using NotificationStatus = Fixedfy.Domain.Notification.ValueObjects.NotificationStatus;
using NotificationUserId = Fixedfy.Domain.Notification.ValueObjects.UserId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 009/T2 offline (SQLite con la MIGRACIÓN REAL): el repositorio
/// <see cref="EfNotificationRepository"/> (puerto exacto
/// <see cref="INotificationRepository"/>). Cubre el aislamiento del feed (triple barrera:
/// filtro global + tenant + ownership, US-4/US-5), el filtro <b>solo InApp</b> (las filas de
/// email jamás entran al feed), el filtro unread, la paginación y la cola cross-tenant
/// allowlistada del job (solo Email+Pending). Sin oráculo cross-tenant ni cross-user.
/// </summary>
public sealed class NotificationRepositorySqliteTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UserA = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid UserB = Guid.Parse("44444444-4444-4444-4444-444444444444");

    // ---------- AddAsync: staging (el commit va por el UoW del handler) ----------

    [Fact]
    public async Task AddAsync_StagesAndPersists_WithTenantFilterIntact()
    {
        await using var fixture = LifecycleSqliteFixture.Create();

        await using var writeContext = fixture.CreateContext(new FixedTenantContext(TenantA));
        var repository = new EfNotificationRepository(writeContext);
        var notification = InAppNotification(TenantA, UserA);

        await repository.AddAsync(notification);
        await writeContext.SaveChangesAsync();

        await using var readContext = fixture.CreateContext(new FixedTenantContext(TenantA));
        var stored = await new EfNotificationRepository(readContext).GetAsync(
            notification.Id, NotificationOrganizationId.From(TenantA), UserA);

        Assert.NotNull(stored);
        Assert.Equal(notification.Id.Value, stored!.Id.Value);
        Assert.Equal(NotificationChannel.InApp, stored.Channel);
        Assert.Equal(NotificationStatus.Sent, stored.Status);
    }

    // ---------- GetAsync: triple barrera (US-4/US-5) ----------

    [Fact]
    public async Task GetAsync_OwnNotification_ReturnsIt()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (id, _, _) = await SeedFeedAsync(fixture);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var stored = await new EfNotificationRepository(context).GetAsync(
            id, NotificationOrganizationId.From(TenantA), UserA);

        Assert.NotNull(stored);
    }

    [Fact]
    public async Task GetAsync_CrossTenantOrForeignOwner_ReturnsNull_WithoutOracle()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (id, _, _) = await SeedFeedAsync(fixture);

        await using var contextA = fixture.CreateContext(new FixedTenantContext(TenantA));
        var repositoryA = new EfNotificationRepository(contextA);

        // Ajena (otro usuario del MISMO tenant): 404 uniforme (US-4).
        Assert.Null(await repositoryA.GetAsync(id, NotificationOrganizationId.From(TenantA), UserB));

        // Otro tenant (el mismo id pedido con la organización equivocada): igual de invisible.
        Assert.Null(await repositoryA.GetAsync(id, NotificationOrganizationId.From(TenantB), UserA));

        // Inexistente.
        Assert.Null(await repositoryA.GetAsync(
            NotificationId.Create(), NotificationOrganizationId.From(TenantA), UserA));
    }

    // ---------- Feed: solo InApp + unread + paginación + ownership ----------

    [Fact]
    public async Task ListPagedAsync_Feed_IsInAppOnly_WithOwnership()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture); // 3 InApp de UserA (1 leída) + 1 email Pending de UserA + 1 InApp de UserB

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var repository = new EfNotificationRepository(context);

        var page = await repository.ListPagedAsync(
            NotificationOrganizationId.From(TenantA), UserA, unreadOnly: false, page: 1, pageSize: 100);

        // Solo InApp y solo PROPIAS: el email Pending de UserA y el InApp de UserB quedan fuera.
        Assert.Equal(3, page.Count);
        Assert.All(page, notification =>
        {
            Assert.Equal(NotificationChannel.InApp, notification.Channel);
            Assert.Equal(UserA, notification.RecipientUserId.Value);
        });
    }

    [Fact]
    public async Task ListPagedAsync_UnreadOnly_ExcludesReadRows()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var repository = new EfNotificationRepository(context);

        var unread = await repository.ListPagedAsync(
            NotificationOrganizationId.From(TenantA), UserA, unreadOnly: true, page: 1, pageSize: 100);

        Assert.Equal(2, unread.Count);
        Assert.All(unread, notification => Assert.Null(notification.ReadAt));
    }

    [Fact]
    public async Task ListPagedAsync_Pagination_SplitsAcrossPages()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var repository = new EfNotificationRepository(context);

        var first = await repository.ListPagedAsync(
            NotificationOrganizationId.From(TenantA), UserA, unreadOnly: false, page: 1, pageSize: 2);
        var second = await repository.ListPagedAsync(
            NotificationOrganizationId.From(TenantA), UserA, unreadOnly: false, page: 2, pageSize: 2);

        Assert.Equal(2, first.Count);
        Assert.Single(second);
        Assert.Equal(
            3, first.Concat(second).Select(notification => notification.Id.Value).Distinct().Count());
    }

    [Fact]
    public async Task CountAsync_MatchesFeedFilter_AndRespectsUnread()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var repository = new EfNotificationRepository(context);

        Assert.Equal(3, await repository.CountAsync(
            NotificationOrganizationId.From(TenantA), UserA, unreadOnly: false));
        Assert.Equal(2, await repository.CountAsync(
            NotificationOrganizationId.From(TenantA), UserA, unreadOnly: true));

        // Ownership: el conteo es del destinatario, no del tenant entero.
        Assert.Equal(0, await repository.CountAsync(
            NotificationOrganizationId.From(TenantA), UserB, unreadOnly: false));
    }

    [Fact]
    public async Task ListPagedAsync_CrossTenant_IsInvisible()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture);

        // Contexto de B: aunque el usuario tuviera filas en A, con la org de B el feed es vacío.
        await using var contextB = fixture.CreateContext(new FixedTenantContext(TenantB));
        var repositoryB = new EfNotificationRepository(contextB);

        var page = await repositoryB.ListPagedAsync(
            NotificationOrganizationId.From(TenantB), UserA, unreadOnly: false, page: 1, pageSize: 100);

        Assert.Empty(page);
    }

    // ---------- Cola de entrega cross-tenant (job, US-3) ----------

    [Fact]
    public async Task ListPendingEmailAsync_CrossTenantQueue_ReadsPendingAndFailedOfAllTenants()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture);

        // Email Pending y Failed del tenant B: la cola del job las ve TODAS (cross-tenant).
        await using var writeContext = fixture.CreateContext(new FixedTenantContext(TenantB));
        var failedOfB = EmailNotification(TenantB, UserB);
        Assert.True(failedOfB.MarkFailed("EmailDelivery.SmtpFailure", Base).IsSuccess);
        await writeContext.Notifications.AddAsync(failedOfB);
        await writeContext.SaveChangesAsync();

        // El job es actor técnico SIN tenant: la cola allowlistada ve TODAS las organizaciones.
        await using var context = fixture.CreateContext(Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance);
        var pending = await new EfNotificationRepository(context).ListPendingEmailAsync(maxBatchSize: 100);

        Assert.Equal(2, pending.Count); // Pending de A + Failed de B; InApp/Sent/Dead fuera
        Assert.All(pending, notification =>
        {
            Assert.Equal(NotificationChannel.Email, notification.Channel);
            Assert.True(
                notification.Status == NotificationStatus.Pending ||
                notification.Status == NotificationStatus.Failed);
        });
    }

    [Fact]
    public async Task ListPendingEmailAsync_ExcludesInAppSentAndDead_KeepsPendingAndFailed()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedFeedAsync(fixture);

        // Email Failed y Dead sembrados: la cola admite Pending|Failed (el reintento de Failed
        // es el ciclo US-3); Sent y Dead (terminal) quedan fuera del scan.
        await using var writeContext = fixture.CreateContext(new FixedTenantContext(TenantA));
        var failedEmail = EmailNotification(TenantA, UserA);
        Assert.True(failedEmail.MarkFailed("EmailDelivery.SmtpFailure", Base).IsSuccess);
        var deadEmail = EmailNotification(TenantA, UserA);
        Assert.True(deadEmail.MarkFailed("EmailDelivery.SmtpFailure", Base).IsSuccess);
        Assert.True(deadEmail.MarkFailed("EmailDelivery.SmtpFailure", Base.AddMinutes(1)).IsSuccess);
        Assert.True(deadEmail.MarkFailed("EmailDelivery.SmtpFailure", Base.AddMinutes(2)).IsSuccess);
        var sentEmail = EmailNotification(TenantA, UserA);
        Assert.True(sentEmail.MarkSent(Base).IsSuccess);
        await writeContext.AddRangeAsync(new[] { failedEmail, deadEmail, sentEmail });
        await writeContext.SaveChangesAsync();

        await using var context = fixture.CreateContext(Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance);
        var queued = await new EfNotificationRepository(context).ListPendingEmailAsync(maxBatchSize: 100);

        // Pending del seed + Failed: 2; Dead/Sent/InApp excluidos.
        Assert.Equal(2, queued.Count);
        Assert.DoesNotContain(queued, notification => notification.Status == NotificationStatus.Dead);
        Assert.DoesNotContain(queued, notification => notification.Status == NotificationStatus.Sent);
        Assert.DoesNotContain(queued, notification => notification.Channel == NotificationChannel.InApp);
    }

    // ---------- seed ----------

    private async Task<NotificationAggregate> SeedAsync(LifecycleSqliteFixture fixture, NotificationAggregate notification)
    {
        await using var writeContext = fixture.CreateContext(new FixedTenantContext(notification.OrganizationId.Value));
        await writeContext.Notifications.AddAsync(notification);
        await writeContext.SaveChangesAsync();
        return notification;
    }

    /// <summary>
    /// Siembra el escenario de feed: 3 InApp de UserA en A (una leída) + 1 email Pending de
    /// UserA en A + 1 InApp de UserB en B. Devuelve (id, usuario, tenant) de la primera InApp.
    /// </summary>
    private async Task<(NotificationId Id, Guid User, Guid Tenant)> SeedFeedAsync(LifecycleSqliteFixture fixture)
    {
        var own = await SeedAsync(fixture, InAppNotification(TenantA, UserA));
        await SeedAsync(fixture, ReadInAppNotification(TenantA, UserA));
        await SeedAsync(fixture, InAppNotification(TenantA, UserA));
        await SeedAsync(fixture, EmailNotification(TenantA, UserA));
        await SeedAsync(fixture, InAppNotification(TenantB, UserB));

        return (own.Id, UserA, TenantA);
    }

    private static NotificationAggregate InAppNotification(Guid tenant, Guid user)
        => NotificationAggregate.ForIncidentAssignedInApp(
            NotificationId.Create(),
            NotificationOrganizationId.From(tenant),
            NotificationUserId.From(user),
            Guid.NewGuid(),
            Base,
            new FixedTestClock(Base));

    private static NotificationAggregate ReadInAppNotification(Guid tenant, Guid user)
    {
        var notification = InAppNotification(tenant, user);
        Assert.True(notification.MarkRead(Base.AddMinutes(1)).IsSuccess);
        return notification;
    }

    private static NotificationAggregate EmailNotification(Guid tenant, Guid user)
        => NotificationAggregate.ForIncidentAssignedEmail(
            NotificationId.Create(),
            NotificationOrganizationId.From(tenant),
            NotificationUserId.From(user),
            Guid.NewGuid(),
            Base,
            new FixedTestClock(Base));

    private sealed class FixedTenantContext(Guid tenantId) : Fixedfy.Application.Ports.ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
