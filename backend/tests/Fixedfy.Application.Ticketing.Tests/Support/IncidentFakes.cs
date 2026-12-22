using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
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

    /// <summary>Registro de llamadas a la cuota de storage (D6-008): orden de guardas del upload.</summary>
    public List<(Guid TenantId, long Bytes)> AllowAddAttachmentCalls { get; } = [];

    public bool AllowCreateTicket(Guid tenantId)
    {
        AllowCreateTicketCalls.Add(tenantId);
        return allowed;
    }

    public bool AllowAddAttachment(Guid tenantId, long bytes)
    {
        AllowAddAttachmentCalls.Add((tenantId, bytes));
        return allowed;
    }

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

/// <summary>
/// Lector de rol efectivo falso (puerto de 007): diccionario usuario → rol canónico
/// (<see cref="TenantRoles"/>); usuario ausente ⇒ <see langword="null"/> (fail-closed, como una
/// membership inexistente/inactiva). Registra las llamadas para probar el orden de guardas.
/// </summary>
public sealed class FakeTenantRoleReader : ITenantRoleReader
{
    public Dictionary<Guid, string?> RolesByUser { get; } = [];
    public List<(Guid UserId, Guid OrganizationId)> Calls { get; } = [];

    public Task<string?> GetEffectiveRoleAsync(Guid userId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        Calls.Add((userId, organizationId));
        return Task.FromResult(RolesByUser.GetValueOrDefault(userId));
    }
}

/// <summary>
/// Lector de permisos falso (puerto de 007): usuario → conjunto de permisos otorgados; usuario
/// ausente o permiso no otorgado ⇒ <see langword="false"/> (fail-closed). Registra las llamadas
/// para probar el reparto del filtrado de internos (una sola consulta por request).
/// </summary>
public sealed class FakeTenantPermissionReader : ITenantPermissionReader
{
    public Dictionary<Guid, HashSet<string>> PermissionsByUser { get; } = [];
    public List<(Guid UserId, Guid OrganizationId, string Permission)> Calls { get; } = [];

    public Task<bool> HasPermissionAsync(Guid userId, Guid organizationId, string permission, CancellationToken cancellationToken = default)
    {
        Calls.Add((userId, organizationId, permission));
        return Task.FromResult(
            PermissionsByUser.TryGetValue(userId, out var granted)
            && granted.Contains(permission));
    }
}

/// <summary>
/// Resolvedor de pools falso (puerto de 007): pools configurables por organización; organización
/// ausente ⇒ listas vacías (tenant sin Agents → EmptyAgentPool / assignee fuera del pool →
/// InvalidAssignee). Devuelve SIEMPRE éxito (los fallos de infraestructura no son objeto de
/// estos tests unitarios).
/// </summary>
public sealed class FakeAgentPoolResolver : IAgentPoolResolver
{
    public Dictionary<Guid, IReadOnlyList<Guid>> AgentsByOrganization { get; } = [];
    public Dictionary<Guid, IReadOnlyList<Guid>> AssignableByOrganization { get; } = [];

    public Task<Result<IReadOnlyList<ActorId>>> GetActiveAgentsAsync(Guid organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ActorId>>(
            (AgentsByOrganization.GetValueOrDefault(organizationId) ?? [])
                .Select(ActorId.From)
                .ToArray()));

    public Task<Result<IReadOnlyList<ActorId>>> GetAssignableUsersAsync(Guid organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ActorId>>(
            (AssignableByOrganization.GetValueOrDefault(organizationId) ?? [])
                .Select(ActorId.From)
                .ToArray()));
}

/// <summary>
/// Lector de timeline falso (puerto de 007): entradas configurables por (organización,
/// incidente). Registra las llamadas CON el flag <c>includeInternal</c> para probar el reparto
/// del filtrado (Application filtra comentarios; el flag viaja al reader para el timeline).
/// </summary>
public sealed class FakeIncidentTimelineReader : IIncidentTimelineReader
{
    public Dictionary<(Guid OrganizationId, Guid IncidentId), List<TimelineEntry>> EntriesByIncident { get; } = [];
    public List<(Guid OrganizationId, Guid IncidentId, bool IncludeInternal)> Calls { get; } = [];

    public Task<IReadOnlyList<TimelineEntry>> GetTimelineAsync(
        Guid organizationId, Guid incidentId, bool includeInternal, CancellationToken cancellationToken = default)
    {
        Calls.Add((organizationId, incidentId, includeInternal));
        var entries = EntriesByIncident.GetValueOrDefault((organizationId, incidentId)) ?? [];
        return Task.FromResult<IReadOnlyList<TimelineEntry>>(entries.ToArray());
    }
}

/// <summary>
/// Contador de round-robin falso (puerto de 007): contador por (organización, categoría) que
/// devuelve el valor ANTES de incrementar (contrato del puerto: primer consumo = 0). Registra
/// las llamadas con el poolCount para probar la rotación y el guard de pool vacío.
/// </summary>
public sealed class FakeAssignmentCounter : IAssignmentCounter
{
    private readonly Dictionary<(Guid OrganizationId, Guid CategoryId), int> _counters = [];

    public List<(Guid OrganizationId, Guid CategoryId, int PoolCount)> Calls { get; } = [];

    public Task<int> NextAsync(Guid organizationId, Guid categoryId, int poolCount, CancellationToken cancellationToken = default)
    {
        Calls.Add((organizationId, categoryId, poolCount));
        var key = (organizationId, categoryId);
        var index = _counters.GetValueOrDefault(key);
        _counters[key] = index + 1;
        return Task.FromResult(index);
    }

    /// <summary>Siembra directa del contador (preparación de estado de test).</summary>
    public void SeedCounter(Guid organizationId, Guid categoryId, int value) =>
        _counters[(organizationId, categoryId)] = value;
}

/// <summary>
/// Guard de estado falso (puerto de 007) sobre el repositorio en memoria: verifica que la fila
/// SIGUE confirmada (id + organización) — como un <c>UPDATE … WHERE status=@from</c> que
/// encontrara la fila. El gancho <see cref="ConflictsToReturn"/> simula que OTRA petición ganó la
/// carrera (0 filas afectadas) durante las siguientes N llamadas: el handler debe responder el
/// MISMO código 409 de la máquina y no publicar eventos.
/// </summary>
public sealed class InMemoryIncidentStatusGuard(IIncidentRepository repository) : IIncidentStatusGuard
{
    /// <summary>Las siguientes N llamadas devuelven <see langword="false"/> (conflicto paralelo).</summary>
    public int ConflictsToReturn { get; set; }

    public int Calls { get; private set; }

    public async Task<bool> SaveWithStatusGuardAsync(Incident incident, IncidentStatus expectedFrom, CancellationToken cancellationToken = default)
    {
        Calls++;

        if (ConflictsToReturn > 0)
        {
            ConflictsToReturn--;
            return false;
        }

        // La fila sigue accesible (id + organización) ⇒ el estado persistido era el esperado.
        var persisted = await repository.GetAsync(incident.Id, incident.OrganizationId, cancellationToken);
        return persisted is not null;
    }
}

/// <summary>
/// Guard de asignación falso (puerto de 017/BE-INTEG-01) sobre el repositorio en memoria:
/// verifica que la fila SIGUE sin asignar (id + organización + «AssignedTo IS NULL»), como un
/// <c>UPDATE … WHERE AssignedTo IS NULL</c> que encontrara la fila libre. El estado «ya asignada
/// en BD» se modela en un registro PROPIO de ids confirmados (el fake comparte INSTANCIAS entre
/// repositorio y handler, de modo que el agregado ya mutado no puede servir de fila «antes del
/// update»). El gancho <see cref="ConflictsToReturn"/> simula que OTRA petición ganó la carrera
/// (0 filas afectadas) durante las siguientes N llamadas: el handler debe responder el MISMO
/// código 409 de D7 y no publicar eventos.
/// </summary>
public sealed class InMemoryIncidentAssigneeGuard(IIncidentRepository repository) : IIncidentAssigneeGuard
{
    /// <summary>Ids de incidencias cuya fila CONFIRMADA ya tiene asignado (simula la BD).</summary>
    private readonly HashSet<Guid> _committedAssignments = [];

    /// <summary>Las siguientes N llamadas devuelven <see langword="false"/> (conflicto paralelo).</summary>
    public int ConflictsToReturn { get; set; }

    public int Calls { get; private set; }

    public async Task<bool> SaveWithAssigneeGuardAsync(Incident incident, CancellationToken cancellationToken = default)
    {
        Calls++;

        if (ConflictsToReturn > 0)
        {
            ConflictsToReturn--;
            return false;
        }

        // La fila confirmada de BD sigue sin asignar ⇒ el update condicional gana (1 fila).
        var persisted = await repository.GetAsync(incident.Id, incident.OrganizationId, cancellationToken);
        if (persisted is null || _committedAssignments.Contains(incident.Id.Value))
        {
            return false;
        }

        _committedAssignments.Add(incident.Id.Value);
        return true;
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

    /// <summary>
    /// Mueve la incidencia al estado indicado POR DOMAIN siguiendo el CAMINO de la máquina D5
    /// (perfil completo de operador, T1) y limpia los eventos generados — preparación de estado
    /// de test (la mutación de test no debe contaminar las aserciones de eventos del handler).
    /// Caminos: <c>Open→InProgress</c>, <c>+Resolved</c>, <c>+Closed</c>.
    /// </summary>
    public static Incident InStatus(Incident incident, IncidentStatus target, DateTimeOffset at)
    {
        var clock = new FixedClock(at);
        var actor = ActorId.From(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"));

        // Cadena D5 válida hasta el target (Open es el estado de nacimiento).
        IncidentStatus[]? path = target == IncidentStatus.Open
            ? []
            : target == IncidentStatus.InProgress
                ? [IncidentStatus.InProgress]
                : target == IncidentStatus.Resolved
                    ? [IncidentStatus.InProgress, IncidentStatus.Resolved]
                    : target == IncidentStatus.Closed
                        ? [IncidentStatus.InProgress, IncidentStatus.Resolved, IncidentStatus.Closed]
                        : null;

        if (path is null)
        {
            throw new InvalidOperationException($"Test factory: unknown status '{target}'");
        }

        foreach (var step in path)
        {
            var transition = incident.TransitionTo(step, canConfirmClose: true, canReopen: true, actor, clock);
            if (transition.IsFailure)
            {
                throw new InvalidOperationException($"Test factory: invalid transition to '{step}'");
            }
        }

        incident.ClearDomainEvents();
        return incident;
    }

    /// <summary>Asigna POR DOMAIN y limpia los eventos (preparación de estado de test).</summary>
    public static Incident WithAssignee(Incident incident, Guid assigneeId, DateTimeOffset at)
    {
        var assign = incident.Assign(
            ActorId.From(assigneeId),
            ActorId.From(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001")),
            new FixedClock(at));

        if (assign.IsFailure)
        {
            throw new InvalidOperationException("Test factory: invalid assignment");
        }

        incident.ClearDomainEvents();
        return incident;
    }

    /// <summary>Añade un comentario POR DOMAIN y limpia los eventos (preparación de estado de test).</summary>
    public static Incident WithComment(Incident incident, Guid authorId, string body, bool isInternal, DateTimeOffset at)
    {
        var comment = incident.AddComment(
            ActorId.From(authorId),
            body,
            isInternal,
            new FixedClock(at));

        if (comment.IsFailure)
        {
            throw new InvalidOperationException("Test factory: invalid comment");
        }

        incident.ClearDomainEvents();
        return incident;
    }

    /// <summary>
    /// Añade un adjunto POR DOMAIN y limpia los eventos (preparación de estado de test, 008):
    /// clave opaca válida y VOs en forma (el saneado de Application es previo; aquí llega ya en
    /// forma). Última en <c>With*</c> para poder controlar el orden de <c>CreatedAt</c>.
    /// </summary>
    public static Incident WithAttachment(
        Incident incident,
        string fileName,
        string contentType,
        long sizeBytes,
        Guid uploadedBy,
        DateTimeOffset at,
        string? storageKey = null)
    {
        var attachment = incident.AddAttachment(
            storageKey ?? Guid.NewGuid().ToString("N"), // clave opaca plana (sin separadores, D4)
            fileName,
            contentType,
            sizeBytes,
            ActorId.From(uploadedBy),
            new FixedClock(at));

        if (attachment.IsFailure)
        {
            throw new InvalidOperationException($"Test factory: invalid attachment '{fileName}'");
        }

        incident.ClearDomainEvents();
        return incident;
    }
}

/// <summary>
/// Storage de ficheros falso (puerto <see cref="Fixedfy.Application.Storage.IFileStorage"/>):
/// devuelve las claves configuradas EN ORDEN y registra cada <c>SaveAsync</c> (contenido y
/// content-type canónico recibidos) para probar que el storage solo se toca tras TODAS las
/// guardas (404/403/409/cuota/413/415) y con el tipo canónico (D3/D4).
/// </summary>
public sealed class FakeFileStorage : Fixedfy.Application.Storage.IFileStorage
{
    private readonly Queue<string> _keys = new();

    /// <summary>Contenido recibido en cada <c>SaveAsync</c> (el stream debe llegar rebobinado a 0 — copia íntegra).</summary>
    public List<(Stream Content, string ContentType, long PositionAtSave)> Saved { get; } = [];

    /// <summary>Encola las claves que <c>SaveAsync</c> devolverá, en orden.</summary>
    public void SeedKeys(params string[] keys)
    {
        foreach (var key in keys)
        {
            _keys.Enqueue(key);
        }
    }

    public Task<string> SaveAsync(Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        if (_keys.Count == 0)
        {
            throw new InvalidOperationException("FakeFileStorage: no keys seeded");
        }

        // Expone la posición del stream en el momento del save: el contrato del puerto es
        // copiar ÍNTEGRO, de modo que tras la validación debe llegar a 0 (rebobinado).
        Saved.Add((content, contentType, content.CanSeek ? content.Position : -1));
        return Task.FromResult(_keys.Dequeue());
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(null);

    public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}

/// <summary>
/// Lector de adjuntos falso (puerto <see cref="IAttachmentReader"/>): filas por
/// (organización, clave) — una clave de otro tenant es indistinguible de una inexistente
/// (ambas devuelven null, como el filtro global EF). Registra las llamadas CON la organización
/// para probar el lookup tenant-scoped (D5).
/// </summary>
public sealed class InMemoryAttachmentReader : IAttachmentReader
{
    public Dictionary<(Guid OrganizationId, string StorageKey), AttachmentDownload> Rows { get; } = [];
    public List<(Guid OrganizationId, string StorageKey)> Calls { get; } = [];

    public Task<AttachmentDownload?> FindAsync(Guid organizationId, string storageKey, CancellationToken cancellationToken = default)
    {
        Calls.Add((organizationId, storageKey));
        return Task.FromResult<AttachmentDownload?>(
            Rows.TryGetValue((organizationId, storageKey), out var row) ? row : null);
    }

    /// <summary>Siembra directa de un adjunto del tenant (preparación de estado de test).</summary>
    public void Seed(Guid organizationId, string storageKey, AttachmentDownload download) =>
        Rows[(organizationId, storageKey)] = download;
}
