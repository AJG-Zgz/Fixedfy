using System.Text.Json;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Proyección READ-ONLY del timeline de una incidencia (spec 007, D4/US-4; implementa el puerto
/// exacto <see cref="IIncidentTimelineReader"/>): los AuditLogs de la incidencia (acciones
/// <c>IncidentCreated</c>, <c>IncidentStateChanged</c>, <c>IncidentAssigned</c>,
/// <c>IncidentCommented</c> — familia escrita por <c>IncidentAuditingBehavior</c> de
/// Application con <see cref="EfIncidentAuditLogger"/>) transformados en entradas
/// <see cref="TimelineEntry"/>. SIN tabla nueva NI doble escritura: la auditoría de cada
/// mutación es la ÚNICA fuente de verdad; la proyección es solo lectura.
/// </summary>
/// <remarks>
/// <para>
/// <b>Contrato de proyección</b>: ≤ <see cref="MaxEntries"/> entradas, orden DESC por
/// <c>OccurredAt</c> con desempate por <c>Id</c> DESC — determinista e IDÉNTICO en todos los
/// motores (el orden se aplica en memoria, ver <see cref="GetTimelineAsync"/>); tenant-scoped
/// por <paramref name="organizationId"/> Y <c>EntityId</c> = id de la
/// incidencia (el actor-email se resuelve por join con Users del MISMO tenant — vía
/// Memberships, atribución histórica: no exige membership activa, patrón del enriquecedor de
/// 006). Una incidencia de otro tenant devuelve lista vacía (indistinguible de una sin
/// historial — sin oráculo, US-4).
/// </para>
/// <para>
/// <b>Summary estructurado (plan §8: los diffs NUNCA se exponen crudos)</b>: por acción —
/// <c>IncidentCreated</c> → «Creada»; <c>IncidentStateChanged</c> → «Open → InProgress» (los
/// valores del diff <c>{from,to}</c> son los del VO acotado); <c>IncidentAssigned</c> →
/// «Asignada a &lt;email&gt;» (email del asignado resuelto tenant-scoped del diff
/// <c>{assigned-to}</c>; si el asignado ya no resuelve dentro del tenant — anonimización RGPD
/// de 004 — el summary cae a «Asignada» sin huecos); <c>IncidentCommented</c> → «Comentario
/// (público|interno)» a partir de <c>{commentId,isInternal,bodyLength}</c>. El CUERPO del
/// comentario jamás se proyecta (solo la marca de visibilidad) y el diff crudo jamás se
/// expone: un diff corrupto o incompleto degrada al texto genérico de la acción (SIEMPRE
/// presente — jamás PII).
/// </para>
/// <para>
/// <b>Reparto del filtrado de internos (D9 en lectura, doc del puerto)</b>: Application decide
/// el flag <paramref name="includeInternal"/> con el permiso
/// <c>Incident:CommentInternal</c> del caller y ESTE reader omite las entradas derivadas de
/// comentarios internos cuando viene en <see langword="false"/> — y SOLO esas (una
/// transición/asignación/creación jamás se oculta por este flag). El filtrado se aplica tras
/// materializar la ventana (≤ <see cref="MaxEntries"/>): el diff JSON no es consultable de
/// forma portable (sin SQL de motor) y la ventana resultante sigue siendo ≤
/// <see cref="MaxEntries"/>; el cuerpo es indistinguible entre «no visible» y «no existe».
/// </para>
/// <para>
/// <b>Aislamiento (AGENTS §15)</b>: el filtro global explícito de <c>AuditLogRecord</c>
/// (<c>TenantId</c> enraizado en <c>FixedfyDbContext.CurrentTenantId</c>,
/// <see cref="FixedfyDbContext.OnModelCreating"/>) y el parámetro
/// <paramref name="organizationId"/> son las dos barreras; sin <c>IgnoreQueryFilters</c>. Sin
/// PII fuera del email de actor/asignado (dato interno del tenant, D8) en los datos
/// proyectados; nada de este reader va a logs.
/// </para>
/// </remarks>
public sealed class EfIncidentTimelineReader(FixedfyDbContext dbContext) : IIncidentTimelineReader
{
    /// <summary>Ventana máxima del timeline (US-4: últimos 50, DESC).</summary>
    public const int MaxEntries = 50;

    /// <summary>Entidad de la familia de acciones del timeline (columna <c>AuditLogs.Entity</c>).</summary>
    private const string IncidentEntity = "Incident";

    /// <summary>
    /// Acciones del ciclo de vida que alimentan el timeline (D4): las de ÉXITO escritas por el
    /// pipeline de auditoría de Application; las variantes <c>*Failed</c> son forense sin
    /// entidad (EntityId null) y jamás entran (el timeline es por INCIDENTE).
    /// </summary>
    private static readonly string[] IncidentActions =
    [
        "IncidentCreated",
        "IncidentStateChanged",
        "IncidentAssigned",
        "IncidentCommented",
    ];

    public async Task<IReadOnlyList<TimelineEntry>> GetTimelineAsync(Guid organizationId, Guid incidentId, bool includeInternal, CancellationToken cancellationToken = default)
    {
        var entityId = incidentId.ToString();

        // El filtro SQL acota por tenant + incidencia + familia de acciones (todo string/Guid:
        // traducible por los tres proveedores); el ORDEN se aplica EN MEMORIA tras materializar:
        // el ORDER BY sobre la columna OccurredAt (DateTimeOffset) NO es traducible por el
        // proveedor SQLite (motor sandbox — Api.Tests —, limitación de EF Core) y rompería el
        // detalle con un 500. Mismo precedente documentado de EfAuditLogReader (004 H16),
        // EfIncidentRepository.ListPagedAsync y GetAsync (comentarios/pool, 007). El volumen por
        // INCIDENCIA es de orden humano (creación + transiciones + asignaciones + comentarios),
        // de modo que materializarlo es proporcional a la actividad del agregado; la ventana
        // (≤ MaxEntries, DESC con desempate por Id) queda idéntica en TODOS los motores.
        var logs = (await dbContext.AuditLogs
            .AsNoTracking()
            .Where(log => log.TenantId == organizationId
                && log.Entity == IncidentEntity
                && log.EntityId == entityId
                && IncidentActions.Contains(log.Action))
            .ToListAsync(cancellationToken))
            .OrderByDescending(log => log.OccurredAt)
            .ThenByDescending(log => log.Id)
            .Take(MaxEntries)
            .ToList();

        // D9 en lectura: con includeInternal en false solo se ocultan las entradas derivadas de
        // comentarios INTERNOS (ver remarks); el resto de la ventana es idéntica.
        var visible = logs
            .Where(log => includeInternal
                || log.Action != "IncidentCommented"
                || !IsInternalComment(log.Diff))
            .ToList();

        var emails = await ResolveEmailsAsync(organizationId, visible, cancellationToken);

        return visible
            .Select(log => new TimelineEntry(
                log.OccurredAt,
                log.Action,
                emails.GetValueOrDefault(log.ActorId ?? Guid.Empty, string.Empty),
                BuildSummary(log, emails)))
            .ToList();
    }

    /// <summary>
    /// Emails del ACTOR de cada entrada y del ASIGNADO citado en los diffs de asignación
    /// (dato interno del tenant, D8): primero los miembros del tenant (proyección escalar de
    /// <c>Memberships</c>) y después los emails de los ids relevantes sobre <c>Users</c> —
    /// entidad global de autenticación SIN filtro; el vínculo con el tenant ES la membership
    /// (patrón del enricher de 006). La atribución es histórica: no exige membership activa
    /// (la anonimización RGPD de 004 es quien sustituye el email).
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> ResolveEmailsAsync(
        Guid organizationId,
        List<AuditLogRecord> logs,
        CancellationToken cancellationToken)
    {
        var actorGuids = new HashSet<Guid>();
        foreach (var log in logs)
        {
            if (log.ActorId is Guid actorId)
            {
                actorGuids.Add(actorId);
            }

            if (log.Action == "IncidentAssigned")
            {
                // El diff puede estar vacío o corrupto (ReadDiff devuelve default/Undefined):
                // TryGetProperty sobre Undefined lanza, de modo que la guarda de Kind es
                // OBLIGATORIA (mismo parse defensivo que en los builders de summary).
                var diff = ReadDiff(log.Diff);
                if (diff.ValueKind == JsonValueKind.Object
                    && diff.TryGetProperty("assignedTo", out var assignedTo)
                    && assignedTo.TryGetGuid(out var assigneeId))
                {
                    actorGuids.Add(assigneeId);
                }
            }
        }

        if (actorGuids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var memberUserIds = await dbContext.Memberships
            .Where(membership => (Guid)membership.OrganizationId == organizationId)
            .Select(membership => membership.UserId.Value)
            .ToListAsync(cancellationToken);

        var targetUserIds = memberUserIds
            .Where(actorGuids.Contains)
            .Distinct()
            .ToList();

        if (targetUserIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var emails = await dbContext.Users
            .AsNoTracking()
            .Where(user => targetUserIds.Contains(user.Id))
            .Select(user => new { Id = user.Id.Value, Email = user.Email.Value })
            .ToListAsync(cancellationToken);

        return emails.ToDictionary(row => row.Id, row => row.Email);
    }

    /// <summary>Summary estructurado por acción (ver remarks: nunca el diff crudo, nunca el body).</summary>
    private static string BuildSummary(AuditLogRecord log, IReadOnlyDictionary<Guid, string> emails) =>
        log.Action switch
        {
            "IncidentCreated" => "Creada",
            "IncidentStateChanged" => BuildTransitionSummary(ReadDiff(log.Diff)),
            "IncidentAssigned" => BuildAssignmentSummary(ReadDiff(log.Diff), emails),
            "IncidentCommented" => BuildCommentSummary(ReadDiff(log.Diff)),
            _ => log.Action, // acción futura de la familia sin summary específico: el nombre de la acción (no el diff)
        };

    private static string BuildTransitionSummary(JsonElement diff) =>
        diff.ValueKind == JsonValueKind.Object
            && diff.TryGetProperty("from", out var from)
            && diff.TryGetProperty("to", out var to)
            && from.ValueKind == JsonValueKind.String
            && to.ValueKind == JsonValueKind.String
            ? $"{from.GetString()} → {to.GetString()}"
            : "Cambio de estado"; // diff corrupto/incompleto: degradación sin exponer el diff crudo

    private static string BuildAssignmentSummary(JsonElement diff, IReadOnlyDictionary<Guid, string> emails)
    {
        if (diff.ValueKind == JsonValueKind.Object
            && diff.TryGetProperty("assignedTo", out var assignedTo)
            && assignedTo.TryGetGuid(out var assigneeId)
            && emails.TryGetValue(assigneeId, out var email)
            && email.Length > 0)
        {
            return $"Asignada a {email}";
        }

        return "Asignada"; // asignado no resuelto dentro del tenant (huérfano/anonimizado): sin huecos ni PII
    }

    private static string BuildCommentSummary(JsonElement diff)
    {
        if (diff.ValueKind == JsonValueKind.Object
            && diff.TryGetProperty("isInternal", out var isInternal)
            && isInternal.ValueKind == JsonValueKind.True)
        {
            return "Comentario (interno)";
        }

        return "Comentario (público)";
    }

    /// <summary>¿Deriva la entrada de un comentario marcado como INTERNO? Solo la marca
    /// <c>true</c> explícita y booleana del diff cuenta (un diff corrupto NO oculta la entrada:
    /// fail-visible en lectura, jamás un comentario público silenciosamente oculto).</summary>
    private static bool IsInternalComment(string? diff)
    {
        var parsed = ReadDiff(diff);

        return parsed.ValueKind == JsonValueKind.Object
            && parsed.TryGetProperty("isInternal", out var isInternal)
            && isInternal.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// Parse defensivo del diff (JSON persistido por el pipeline de auditoría). NUNCA lanza:
    /// un diff vacío/corrupto devuelve <see cref="JsonElement"/> <c>default</c> (ValueKind
    /// <see cref="JsonValueKind.Undefined"/>) y los builders degradan al texto genérico — el
    /// contenido crudo del diff jamás llega a la proyección (sin PII, plan §8).
    /// </summary>
    private static JsonElement ReadDiff(string? diff)
    {
        if (string.IsNullOrWhiteSpace(diff))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(diff);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
