using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;
using NotificationOrganizationId = Fixedfy.Domain.Notification.ValueObjects.OrganizationId;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Notification.Tests.Support;

/// <summary>Ids de tenant/usuario estables para los tests de aislamiento A-no-ve-B (US-5).</summary>
internal static class TestTenants
{
    public static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static readonly Guid UserReporter = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid UserAgent = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    public static readonly Guid UserAgent2 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
}

/// <summary>Reloj fijo: implementa AMBOS puertos de reloj (Application y Domain.Abstractions),
/// como <c>SystemDateTimeProvider</c> de Infrastructure.</summary>
internal sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider, DateTimeProvider
{
    public DateTimeOffset UtcNow => now;

    public static FixedClock Default { get; } = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
}

/// <summary>
/// Contexto de tenant FALSO: los handlers toman el TenantId SIEMPRE de aquí (AGENTS §15),
/// nunca de la petición; los tests fijan el tenant desde este puerto.
/// </summary>
internal sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
{
    public Guid? TenantId => tenantId;
}

/// <summary>
/// Repositorio en memoria de <see cref="Notification"/> que REPRODUCE el contrato de
/// <see cref="INotificationRepository"/> (T2): <see cref="INotificationRepository.AddAsync"/>
/// solo pone en cola (stage) y el ÚNICO commit es el delegado del
/// <see cref="FakeUnitOfWork"/> (<c>SaveChangesAsync</c>). Las queries leen SOLO el almacén
/// confirmado y FILTRAN como hará T2: feed in-app por (tenant, destinatario) con opcional
/// unread; la cola de email es cross-tenant a propósito (contrato del job del sistema).
/// Sin promesa de orden: Application ordena (dual-BD).
/// </summary>
internal sealed class InMemoryNotificationRepository : INotificationRepository
{
    private readonly List<NotificationAggregate> _committed = [];
    private readonly List<NotificationAggregate> _staged = [];
    private int _saveChangesCalls;

    public int SaveChangesCalls => _saveChangesCalls;

    /// <summary>Filas confirmadas (lo que una query de BD vería ahora mismo).</summary>
    public IReadOnlyList<NotificationAggregate> Committed => _committed;

    public Task AddAsync(NotificationAggregate notification, CancellationToken cancellationToken = default)
    {
        _staged.Add(notification);
        return Task.CompletedTask;
    }

    public Task<NotificationAggregate?> GetAsync(NotificationId id, NotificationOrganizationId organizationId, Guid recipientUserId, CancellationToken cancellationToken = default)
    {
        var found = _committed.FirstOrDefault(notification =>
            notification.Id.Value == id.Value
            && notification.OrganizationId.Value == organizationId.Value
            && notification.RecipientUserId.Value == recipientUserId);

        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<NotificationAggregate>> ListPagedAsync(NotificationOrganizationId organizationId, Guid recipientUserId, bool unreadOnly, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var rows = _committed
            .Where(notification => notification.OrganizationId.Value == organizationId.Value)
            .Where(notification => notification.RecipientUserId.Value == recipientUserId)
            .Where(notification => notification.Channel == NotificationChannel.InApp) // el feed ES in-app (contrato T1)
            .Where(notification => !unreadOnly || notification.ReadAt is null)
            .ToArray();

        return Task.FromResult<IReadOnlyList<NotificationAggregate>>(rows);
    }

    public Task<int> CountAsync(NotificationOrganizationId organizationId, Guid recipientUserId, bool unreadOnly, CancellationToken cancellationToken = default)
    {
        var count = _committed.Count(notification =>
            notification.OrganizationId.Value == organizationId.Value
            && notification.RecipientUserId.Value == recipientUserId
            && notification.Channel == NotificationChannel.InApp
            && (!unreadOnly || notification.ReadAt is null));

        return Task.FromResult(count);
    }

    public Task<IReadOnlyList<NotificationAggregate>> ListPendingEmailAsync(int maxBatchSize, CancellationToken cancellationToken = default)
    {
        var rows = _committed
            .Where(notification => notification.Channel == NotificationChannel.Email
                && notification.Status == NotificationStatus.Pending)
            .Take(maxBatchSize)
            .ToArray();

        return Task.FromResult<IReadOnlyList<NotificationAggregate>>(rows);
    }

    /// <summary>Commit delegado del <see cref="FakeUnitOfWork"/>: vacía el stage al confirmado.</summary>
    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        _saveChangesCalls++;
        _committed.AddRange(_staged);
        _staged.Clear();
        return Task.CompletedTask;
    }

    /// <summary>Siembra directa en el almacén confirmado (preparación de estado de test).</summary>
    public void SeedCommitted(IEnumerable<NotificationAggregate> notifications) => _committed.AddRange(notifications);
}

/// <summary>
/// Lookup de participantes FALSO (contrato de <see cref="IIncidentParticipantsLookup"/>): mapa
/// (organizationId, incidentId) → participantes o <c>null</c>. Clave ausente ≡ incidente
/// no resoluble (purga/aislamiento) → null (el handler SKIPea).
/// </summary>
internal sealed class FakeParticipantsLookup : IIncidentParticipantsLookup
{
    private readonly Dictionary<(Guid OrganizationId, Guid IncidentId), IncidentParticipants?> _participants = [];

    /// <summary>Número de consultas recibidas (para asertar que solo se consulta cuando toca).</summary>
    public int Calls { get; private set; }

    public void Seed(Guid organizationId, Guid incidentId, Guid creatorId, Guid? assigneeId, string reference) =>
        _participants[(organizationId, incidentId)] = new IncidentParticipants(creatorId, assigneeId, reference);

    /// <summary>Siembra un incidente NO RESOLUBLE (respuesta null explícita).</summary>
    public void SeedUnresolvable(Guid organizationId, Guid incidentId) =>
        _participants[(organizationId, incidentId)] = null;

    public Task<IncidentParticipants?> GetCreatorAndAssigneeAsync(Guid organizationId, Guid incidentId, CancellationToken cancellationToken = default)
    {
        Calls++;

        return Task.FromResult(_participants.TryGetValue((organizationId, incidentId), out var participants)
            ? participants
            : null);
    }
}

/// <summary>Fábrica de eventos de Ticketing (payload mínimo de 006-008) para tests de consumidores.</summary>
internal static class TestEvents
{
    public static readonly DateTimeOffset OccurredAt = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    public static IncidentCreated IncidentCreated(Guid tenantId, Guid incidentId, Guid creatorId, string reference = "INC-000001") =>
        new(
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentId.From(incidentId),
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(tenantId),
            Fixedfy.Domain.Ticketing.ValueObjects.Reference.Create(reference).Value,
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentTitle.Create("La impresora no imprime").Value,
            Fixedfy.Domain.Ticketing.ValueObjects.CategoryId.From(Guid.NewGuid()),
            Fixedfy.Domain.Ticketing.ValueObjects.PriorityId.From(Guid.NewGuid()),
            Fixedfy.Domain.Ticketing.ValueObjects.ActorId.From(creatorId),
            OccurredAt);

    public static IncidentStateChanged IncidentStateChanged(Guid tenantId, Guid incidentId, Guid actorId, string to)
    {
        var target = to switch
        {
            "Open" => Fixedfy.Domain.Ticketing.ValueObjects.IncidentStatus.Open,
            "InProgress" => Fixedfy.Domain.Ticketing.ValueObjects.IncidentStatus.InProgress,
            "Resolved" => Fixedfy.Domain.Ticketing.ValueObjects.IncidentStatus.Resolved,
            _ => Fixedfy.Domain.Ticketing.ValueObjects.IncidentStatus.Closed,
        };

        return new IncidentStateChanged(
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentId.From(incidentId),
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(tenantId),
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentStatus.Open,
            target,
            Fixedfy.Domain.Ticketing.ValueObjects.ActorId.From(actorId),
            OccurredAt);
    }

    public static IncidentAssigned IncidentAssigned(Guid tenantId, Guid incidentId, Guid actorId, Guid assigneeId) =>
        new(
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentId.From(incidentId),
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(tenantId),
            Fixedfy.Domain.Ticketing.ValueObjects.ActorId.From(actorId),
            Fixedfy.Domain.Ticketing.ValueObjects.ActorId.From(assigneeId),
            OccurredAt);

    public static IncidentCommented IncidentCommented(Guid tenantId, Guid incidentId, Guid authorId, bool isInternal = false) =>
        new(
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentId.From(incidentId),
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(tenantId),
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentCommentId.Create(),
            Fixedfy.Domain.Ticketing.ValueObjects.ActorId.From(authorId),
            isInternal,
            OccurredAt);

    public static IncidentAttachmentAdded IncidentAttachmentAdded(Guid tenantId, Guid incidentId, Guid uploaderId) =>
        new(
            Fixedfy.Domain.Ticketing.ValueObjects.IncidentId.From(incidentId),
            Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(tenantId),
            Fixedfy.Domain.Ticketing.ValueObjects.AttachmentId.Create(),
            1024,
            Fixedfy.Domain.Ticketing.ValueObjects.ActorId.From(uploaderId),
            OccurredAt);
}
