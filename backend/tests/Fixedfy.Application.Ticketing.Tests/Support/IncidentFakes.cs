using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests.Support;

/// <summary>
/// Fakes para los casos de uso de incidencias (spec 006). Replica el estilo de
/// <c>TicketingFakes.cs</c> de 005: repositorios en memoria con staging + commit único,
/// comportamiento de índice único simulado en el commit (como en BD) y ganchos para
/// simular carreras/concurrencia SIN base de datos. Los ids de tenant estables
/// (<c>TestTenants</c>) y el reloj fijo (<c>FixedClock</c>) se reutilizan de allí.
/// </summary>
/// <summary>
/// Repositorio en memoria de <see cref="Incident"/> que REPRODUCE el contrato de
/// <see cref="IIncidentRepository"/>: <c>AddAsync</c> solo pone en cola y
/// <see cref="IIncidentRepository.SaveChangesAsync"/> es el ÚNICO commit. La violación del índice
/// único <c>(OrganizationId, Reference)</c> se simula en el commit (como en BD).
/// <para>
/// <see cref="ListPagedAsync"/> NO ordena (contrato del puerto: sin promesa de orden) — devuelve
/// las filas confirmadas en orden de inserción para PROBAR que Application ordena por
/// <c>CreatedAt</c> DESC.
/// </para>
/// </summary>
public sealed class InMemoryIncidentRepository : IIncidentRepository
{
    /// <summary>Filas CONFIRMADAS en orden de inserción (lo que una query de BD vería ahora mismo).</summary>
    private readonly List<Incident> _committed = [];
    private readonly List<Incident> _staged = [];
    private int _saveChangesCalls;

    /// <summary>
    /// Gancho de carrera del índice único (D1): durante los siguientes N commits SIMULA que otra
    /// petición confirmó primero una referencia que colisiona — el save NO persiste nada (la
    /// transacción completa se descarta) y lanza <see cref="ReferenceConflictException"/>. Con 0
    /// los commits aplican la regla de unicidad normal.
    /// </summary>
    public int ConflictsToThrow { get; set; }

    public int SaveChangesCalls => _saveChangesCalls;

    /// <summary>Filas confirmadas de UNA organización (aislamiento simulado, AGENTS §15).</summary>
    public IReadOnlyList<Incident> Committed(Guid organizationId) =>
        _committed.Where(incident => incident.OrganizationId.Value == organizationId).ToArray();

    public Task<Incident?> GetAsync(IncidentId incidentId, OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        var found = _committed.FirstOrDefault(incident =>
            incident.Id.Value == incidentId.Value
            && incident.OrganizationId.Value == organizationId.Value);
        return Task.FromResult(found);
    }

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_committed.Count(incident => incident.OrganizationId.Value == organizationId.Value));

    public Task<IReadOnlyList<Incident>> ListPagedAsync(OrganizationId organizationId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        // Sin promesa de orden (contrato): orden de inserción; el skip/take simula el paging SQL.
        var rows = _committed
            .Where(incident => incident.OrganizationId.Value == organizationId.Value)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToArray();
        return Task.FromResult<IReadOnlyList<Incident>>(rows);
    }

    public Task AddAsync(Incident incident, CancellationToken cancellationToken = default)
    {
        _staged.Add(incident);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        _saveChangesCalls++;

        if (ConflictsToThrow > 0)
        {
            ConflictsToThrow--;
            _staged.Clear();
            throw new ReferenceConflictException(new InvalidOperationException("simulated unique index violation"));
        }

        // Índice único (OrganizationId, Reference): colisión contra filas YA confirmadas.
        var conflict = _staged.FirstOrDefault(staged => _committed.Any(committed =>
            committed.OrganizationId.Value == staged.OrganizationId.Value
            && !ReferenceEquals(committed, staged)
            && string.Equals(committed.Reference.Value, staged.Reference.Value, StringComparison.Ordinal)));

        if (conflict is not null)
        {
            _staged.Clear();
            throw new ReferenceConflictException(new InvalidOperationException("simulated unique index violation"));
        }

        _committed.AddRange(_staged);
        _staged.Clear();
        return Task.CompletedTask;
    }

    /// <summary>Siembra directa en el almacén confirmado (preparación de estado de test).</summary>
    public void SeedCommitted(IEnumerable<Incident> incidents)
    {
        foreach (var incident in incidents)
        {
            _committed.Add(incident);
        }
    }
}

/// <summary>
/// Contador de referencias en memoria que REPRODUCE el contrato de
/// <see cref="IReferenceCounter"/>: <c>GetLastNumberAsync</c> es SOLO lectura (0 sin fila) y
/// <c>TryIncrementAsync</c> incrementa atómicamente (consecutivo). El gancho
/// <see cref="ConflictsBeforeSuccess"/> simula el conflicto de concurrencia optimista del puerto
/// (devuelve null sin incrementar) durante los primeros N intentos.
/// <para>
/// NOTA de simulación: ante un conflicto de ÍNDICE ÚNICO real (guardado), la transacción completa
/// —incluido el incremento— se deshace en BD; este fake NO deshace el incremento, de modo que el
/// reintento del handler produce el número SIGUIENTE (simula que la petición ganadora avanzó el
/// contador), el escenario de éxito con nueva referencia de US-1.
/// </para>
/// </summary>
public sealed class FakeReferenceCounter : IReferenceCounter
{
    private readonly Dictionary<Guid, int> _lastNumbers = [];

    /// <summary>Los primeros N <c>TryIncrementAsync</c> devuelven null (conflicto de concurrencia).</summary>
    public int ConflictsBeforeSuccess { get; set; }

    public int TryIncrementCalls { get; private set; }
    public int GetLastNumberCalls { get; private set; }

    public Task<int> GetLastNumberAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        GetLastNumberCalls++;
        return Task.FromResult(GetLastNumber(organizationId));
    }

    public int GetLastNumber(OrganizationId organizationId) =>
        _lastNumbers.GetValueOrDefault(organizationId.Value);

    public Task<int?> TryIncrementAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        TryIncrementCalls++;

        if (ConflictsBeforeSuccess > 0)
        {
            ConflictsBeforeSuccess--;
            return Task.FromResult<int?>(null);
        }

        var next = GetLastNumber(organizationId) + 1;
        _lastNumbers[organizationId.Value] = next;
        return Task.FromResult<int?>(next);
    }

    /// <summary>Siembra directa del contador (preparación de estado de test).</summary>
    public void SeedLastNumber(OrganizationId organizationId, int lastNumber) =>
        _lastNumbers[organizationId.Value] = lastNumber;
}

/// <summary>
/// Guard de cuota falso (canal del puerto <see cref="IQuotaGuard"/>): devuelve el permiso
/// configurado y registra las llamadas para probar el ORDEN de guardas (la cuota se evalúa
/// ANTES de tocar el contador, regla 4 — con cuota denegada el contador NO se incrementa).
/// </summary>
public sealed class FakeQuotaGuard(bool allowed) : IQuotaGuard
{
    public List<Guid> AllowCreateTicketCalls { get; } = [];

    public bool AllowCreateTicket(Guid tenantId)
    {
        AllowCreateTicketCalls.Add(tenantId);
        return allowed;
    }

    public bool AllowAddAttachment(Guid tenantId, long bytes) => allowed;

    public bool AllowInviteUser(Guid tenantId) => allowed;
}

/// <summary>
/// Enriquecedor falso (<see cref="IIncidentReadEnricher"/>): diccionarios configurables desde el
/// test; registra la organización y los ids solicitados para probar que el lote queda acotado
/// por tenant (AGENTS §15).
/// </summary>
public sealed class FakeIncidentReadEnricher : IIncidentReadEnricher
{
    public Dictionary<Guid, string> CategoryNames { get; set; } = [];
    public Dictionary<Guid, string> PriorityNames { get; set; } = [];
    public Dictionary<Guid, string> UserEmails { get; set; } = [];

    public List<(Guid OrganizationId, IReadOnlyCollection<Guid> IncidentIds)> Calls { get; } = [];

    public Task<IncidentEnrichment> EnrichAsync(
        OrganizationId organizationId,
        IReadOnlyCollection<Incident> incidents,
        CancellationToken cancellationToken = default)
    {
        Calls.Add((organizationId.Value, incidents.Select(incident => incident.Id.Value).ToArray()));
        return Task.FromResult(new IncidentEnrichment(CategoryNames, PriorityNames, UserEmails));
    }
}

/// <summary>Auditor grabador de incidencias: registra las entradas del behavior de 006.</summary>
public sealed class RecordingIncidentAuditLogger : IIncidentAuditLogger
{
    public List<IncidentAuditLogEntry> Entries { get; } = [];

    public Task LogAsync(IncidentAuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

/// <summary>Fábrica de agregados <see cref="Incident"/> para preparar estado de test.</summary>
public static class TestIncidents
{
    /// <summary>Crea (sin persistir) una incidencia válida con la marca de tiempo dada.</summary>
    public static Incident Create(
        Guid organizationId,
        int counterValue,
        DateTimeOffset createdAt,
        string title = "Soporte",
        string description = "Descripción",
        Guid? actorId = null,
        Guid? categoryId = null,
        Guid? priorityId = null)
    {
        var clock = new FixedClock(createdAt);
        var reference = Domain.Ticketing.ValueObjects.Reference.Next(counterValue);
        if (reference.IsFailure)
        {
            throw new InvalidOperationException("Test factory: invalid reference");
        }

        var createResult = Incident.Create(
            OrganizationId.From(organizationId),
            reference.Value.Value,
            title,
            description,
            CategoryId.From(categoryId ?? Guid.Parse("cccccccc-0000-0000-0000-000000000001")),
            PriorityId.From(priorityId ?? Guid.Parse("dddddddd-0000-0000-0000-000000000001")),
            ActorId.From(actorId ?? Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001")),
            clock);

        if (createResult.IsFailure)
        {
            throw new InvalidOperationException($"Test factory: invalid incident '{title}'");
        }

        createResult.Value.ClearDomainEvents();
        return createResult.Value;
    }
}
