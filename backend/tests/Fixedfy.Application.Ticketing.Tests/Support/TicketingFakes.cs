using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using MediatR;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests.Support;

/// <summary>Ids de tenant estables para los tests de aislamiento A-no-ve-B.</summary>
internal static class TestTenants
{
    public static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
}

/// <summary>Reloj fijo: todas las marcas de tiempo del test son deterministas.</summary>
internal sealed class FixedClock(DateTimeOffset now) : DateTimeProvider
{
    public DateTimeOffset UtcNow => now;
}

/// <summary>
/// Contexto de tenant FALSO: los handlers toman el TenantId SIEMPRE de aquí (AGENTS §15),
/// nunca de la petición; los tests fijan el tenant desde este puerto.
/// </summary>
internal sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
{
    public Guid? TenantId => tenantId;
}

/// <summary>Auditor grabador: registra las entradas que el behavior/handler escribe.</summary>
internal sealed class RecordingTaxonomyAuditLogger : ITaxonomyAuditLogger
{
    public List<TaxonomyAuditLogEntry> Entries { get; } = [];

    public Task LogAsync(TaxonomyAuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Publisher grabador: registra los eventos de dominio que los handlers publican tras el
/// commit (patrón de los handlers de 003: publish DESPUÉS de SaveChanges).
/// </summary>
internal sealed class RecordingPublisher : IPublisher
{
    public List<object> Published { get; } = [];

    public INotificationPublisher Publisher => null!; // nunca invocado por el código bajo prueba

    public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification
    {
        Published.Add(notification!);
        return Task.CompletedTask;
    }

    public Task Publish(object notification, CancellationToken cancellationToken = default)
    {
        Published.Add(notification);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Repositorio en memoria de <see cref="Category"/> que REPRODUCE el contrato de
/// <see cref="ICategoryRepository"/>: <c>AddAsync</c>/<c>AddRangeAsync</c> solo ponen en cola y
/// <see cref="SaveChangesAsync"/> es el ÚNICO commit. La violación del índice único
/// <c>(OrganizationId, NameKey)</c> se simula en el commit (como en BD): en cola que colisiona
/// con una fila ya confirmada lanza <see cref="CategoryNameConflictException"/> sin persistir
/// nada (transacción completa), el mismo comportamiento que T3 traducirá de
/// <c>DbUpdateException</c>.
/// </summary>
internal sealed class InMemoryCategoryRepository : ICategoryRepository
{
    /// <summary>Claves CONFIRMADAS (id, organización, NameKey) — lo que una query de BD vería.</summary>
    private readonly List<(Guid Id, Guid OrganizationId, string NameKey)> _committedKeys = [];

    /// <summary>Entidades vivas confirmadas (referencias; mutaciones sin commit no son visibles en queries).</summary>
    private readonly Dictionary<Guid, Category> _committedEntities = [];
    private readonly List<Category> _staged = [];
    private int _saveChangesCalls;

    /// <summary>
    /// Gancho de carrera (US-1): si está asignado, el commit SIMULA que otra petición confirmó
    /// sus filas justo antes (el gancho las escribe) y lanza el conflicto de unicidad — el
    /// SaveChanges de ESTA petición no persiste nada.
    /// </summary>
    public Action? CommitRaceWinner { get; set; }

    public int SaveChangesCalls => _saveChangesCalls;

    /// <summary>Filas confirmadas (lo que una query de BD vería ahora mismo).</summary>
    public int CommittedCount => _committedKeys.Count;

    public Task<Category?> GetAsync(CategoryId categoryId, OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        var found = _committedKeys.Any(key =>
            key.Id == categoryId.Value && key.OrganizationId == organizationId.Value);
        return Task.FromResult(found ? _committedEntities[categoryId.Value] : null);
    }

    public Task<Category?> GetByNameKeyAsync(OrganizationId organizationId, string nameKey, CancellationToken cancellationToken = default)
    {
        var key = _committedKeys.FirstOrDefault(candidate =>
            candidate.OrganizationId == organizationId.Value
            && string.Equals(candidate.NameKey, nameKey, StringComparison.Ordinal));
        return Task.FromResult(key.Id == default ? null : _committedEntities[key.Id]);
    }

    public Task<IReadOnlyList<Category>> ListAsync(OrganizationId organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Category>>(_committedKeys
            .Where(key => key.OrganizationId == organizationId.Value)
            .Select(key => _committedEntities[key.Id])
            .ToArray());

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_committedKeys.Count(key => key.OrganizationId == organizationId.Value));

    public Task AddAsync(Category category, CancellationToken cancellationToken = default)
    {
        _staged.Add(category);
        return Task.CompletedTask;
    }

    public Task AddRangeAsync(IReadOnlyList<Category> categories, CancellationToken cancellationToken = default)
    {
        _staged.AddRange(categories);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        _saveChangesCalls++;

        if (CommitRaceWinner is not null)
        {
            // La otra petición confirmó primero; el índice único rechaza el INSERT de ESTA
            // petición y la transacción completa se descarta (nada en cola llega a confirmado).
            CommitRaceWinner();
            CommitRaceWinner = null;
            _staged.Clear();
            throw new CategoryNameConflictException(new InvalidOperationException("simulated unique index violation"));
        }

        var conflict = _staged.FirstOrDefault(staged => _committedKeys.Any(committed =>
            committed.OrganizationId == staged.OrganizationId.Value
            && committed.Id != staged.Id.Value
            && string.Equals(committed.NameKey, staged.NameKey, StringComparison.Ordinal)));

        if (conflict is not null)
        {
            _staged.Clear();
            throw new CategoryNameConflictException(new InvalidOperationException("simulated unique index violation"));
        }

        foreach (var category in _staged)
        {
            _committedKeys.Add((category.Id.Value, category.OrganizationId.Value, category.NameKey));
            _committedEntities[category.Id.Value] = category;
        }

        _staged.Clear();
        return Task.CompletedTask;
    }

    /// <summary>Siembra directa en el almacén confirmado (preparación de estado de test).</summary>
    public void SeedCommitted(IEnumerable<Category> categories)
    {
        foreach (var category in categories)
        {
            _committedKeys.Add((category.Id.Value, category.OrganizationId.Value, category.NameKey));
            _committedEntities[category.Id.Value] = category;
        }
    }
}

/// <summary>Repositorio en memoria de <see cref="Priority"/>: mismo contrato simulado.</summary>
internal sealed class InMemoryPriorityRepository : IPriorityRepository
{
    /// <summary>Claves CONFIRMADAS (id, organización, NameKey) — lo que una query de BD vería.</summary>
    private readonly List<(Guid Id, Guid OrganizationId, string NameKey)> _committedKeys = [];

    /// <summary>Entidades vivas confirmadas (referencias; mutaciones sin commit no son visibles en queries).</summary>
    private readonly Dictionary<Guid, Priority> _committedEntities = [];
    private readonly List<Priority> _staged = [];
    private int _saveChangesCalls;

    public Action? CommitRaceWinner { get; set; }

    public int SaveChangesCalls => _saveChangesCalls;

    /// <summary>Filas confirmadas (lo que una query de BD vería ahora mismo).</summary>
    public int CommittedCount => _committedKeys.Count;

    public Task<Priority?> GetAsync(PriorityId priorityId, OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        var found = _committedKeys.Any(key =>
            key.Id == priorityId.Value && key.OrganizationId == organizationId.Value);
        return Task.FromResult(found ? _committedEntities[priorityId.Value] : null);
    }

    public Task<Priority?> GetByNameKeyAsync(OrganizationId organizationId, string nameKey, CancellationToken cancellationToken = default)
    {
        var key = _committedKeys.FirstOrDefault(candidate =>
            candidate.OrganizationId == organizationId.Value
            && string.Equals(candidate.NameKey, nameKey, StringComparison.Ordinal));
        return Task.FromResult(key.Id == default ? null : _committedEntities[key.Id]);
    }

    public Task<IReadOnlyList<Priority>> ListAsync(OrganizationId organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Priority>>(_committedKeys
            .Where(key => key.OrganizationId == organizationId.Value)
            .Select(key => _committedEntities[key.Id])
            .ToArray());

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_committedKeys.Count(key => key.OrganizationId == organizationId.Value));

    public Task AddAsync(Priority priority, CancellationToken cancellationToken = default)
    {
        _staged.Add(priority);
        return Task.CompletedTask;
    }

    public Task AddRangeAsync(IReadOnlyList<Priority> priorities, CancellationToken cancellationToken = default)
    {
        _staged.AddRange(priorities);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        _saveChangesCalls++;

        if (CommitRaceWinner is not null)
        {
            CommitRaceWinner();
            CommitRaceWinner = null;
            _staged.Clear();
            throw new PriorityNameConflictException(new InvalidOperationException("simulated unique index violation"));
        }

        var conflict = _staged.FirstOrDefault(staged => _committedKeys.Any(committed =>
            committed.OrganizationId == staged.OrganizationId.Value
            && committed.Id != staged.Id.Value
            && string.Equals(committed.NameKey, staged.NameKey, StringComparison.Ordinal)));

        if (conflict is not null)
        {
            _staged.Clear();
            throw new PriorityNameConflictException(new InvalidOperationException("simulated unique index violation"));
        }

        foreach (var priority in _staged)
        {
            _committedKeys.Add((priority.Id.Value, priority.OrganizationId.Value, priority.NameKey));
            _committedEntities[priority.Id.Value] = priority;
        }

        _staged.Clear();
        return Task.CompletedTask;
    }

    public void SeedCommitted(IEnumerable<Priority> priorities)
    {
        foreach (var priority in priorities)
        {
            _committedKeys.Add((priority.Id.Value, priority.OrganizationId.Value, priority.NameKey));
            _committedEntities[priority.Id.Value] = priority;
        }
    }
}

/// <summary>Fábrica de agregados de taxonomía para preparar estado de test.</summary>
internal static class TestTaxonomy
{
    public static readonly FixedClock Clock = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));

    public static Category Category(
        string name,
        Guid? organizationId = null,
        string? description = null,
        bool isActive = true)
    {
        var createResult = Domain.Ticketing.Category.Create(
            OrganizationId.From(organizationId ?? TestTenants.TenantA), name, description, Clock);
        if (createResult.IsFailure)
        {
            throw new InvalidOperationException($"Test factory: invalid category '{name}'");
        }

        var category = createResult.Value;
        if (!isActive)
        {
            category.Deactivate(Clock);
        }

        category.ClearDomainEvents();
        return category;
    }

    public static Priority Priority(
        string name,
        int sortOrder,
        Guid? organizationId = null,
        bool isActive = true)
    {
        var createResult = Domain.Ticketing.Priority.Create(
            OrganizationId.From(organizationId ?? TestTenants.TenantA), name, sortOrder, Clock);
        if (createResult.IsFailure)
        {
            throw new InvalidOperationException($"Test factory: invalid priority '{name}'");
        }

        var priority = createResult.Value;
        if (!isActive)
        {
            priority.Deactivate(Clock);
        }

        priority.ClearDomainEvents();
        return priority;
    }
}
