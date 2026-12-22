using System.Reflection;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="Incident"/> (spec 006, tarea T3; implementa el puerto
/// exacto <see cref="IIncidentRepository"/>). Mismo patrón que los repos de 003/005: TODOS los
/// repos comparten el <c>DbContext</c> scoped de la petición, de modo que el incremento del
/// contador (<c>EfReferenceCounter.TryIncrementAsync</c>), el staging y el
/// <see cref="SaveChangesAsync"/> final participan de la MISMA transacción (boundary
/// transaccional único, D1).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: cada método lleva el parámetro
/// <paramref name="organizationId"/> como segunda barrera junto al filtro global de la
/// convención (primera barrera, enraizado en <c>FixedfyDbContext.CurrentTenantId</c>). Las
/// consultas NO usan <c>IgnoreQueryFilters</c> (escáner H1). Un incidente de otro tenant es
/// indistinguible de uno inexistente (ambos <see langword="null"/> / no cuentan / no aparecen)
/// — sin oráculo cross-tenant (US-2/US-3).
/// </para>
/// <para>
/// <b>Árbol transaccional de la creación (D1, contrato de los puertos)</b>: el
/// <see cref="IReferenceCounter.TryIncrementAsync"/> ABRE la transacción explícita del contexto
/// scoped si no existe ninguna (idempotente) y este <see cref="SaveChangesAsync"/> la CIERRA
/// con commit (o la deshace con rollback ante fallo). Sin transacción ambiental el save es el
/// implícito de EF (flujo sin contador). Si el caso de uso aborta tras reservar número sin
/// guardar (solo posible con <c>Reference.*</c> corrupto), el dispose del contexto scoped
/// deshace la transacción abierta: nunca queda un número consumido sin incidente.
/// </para>
/// <para>
/// <b>Unicidad (regla 2)</b>: ante violación del índice único
/// <c>(OrganizationId, Reference)</c> durante el guardado, la <see cref="DbUpdateException"/> se
/// traduce a <see cref="ReferenceConflictException"/> (discriminación por índice/entidad en
/// <see cref="IncidentUniqueViolationTranslator"/>); la transacción completa — incluido el
/// incremento del contador — se deshace y las altas pendientes se desacoplan, de modo que el
/// reintento del handler (máx. 3) reserva un NUEVO número. Errores NO reconocidos se propagan
/// intactos.
/// </para>
/// </remarks>
public sealed class EfIncidentRepository(FixedfyDbContext dbContext) : IIncidentRepository
{
    /// <summary>
    /// Lectura tenant-scoped de la raíz CON su conversación (007 US-4: el detalle monta
    /// <c>IncidentDetail.Comments</c> desde el agregado) y CON sus adjuntos (008 US-3: el
    /// detalle monta <c>IncidentDetail.Attachments</c> desde el agregado). Dos barreras de
    /// aislamiento: el filtro global de la convención (Incidents) y de los filtros declarados
    /// para <c>IncidentComment</c>/<c>Attachment</c> en <see cref="FixedfyDbContext.OnModelCreating"/>
    /// (propiedad shadow de tenant) más el parámetro <paramref name="organizationId"/> explícito
    /// en TODAS las consultas. Un incidente de otro tenant es indistinguible de uno inexistente
    /// (<see langword="null"/> — sin oráculo, US-1/US-2/US-3). Los comentarios se ordenan en
    /// memoria (<c>CreatedAt</c> asc, desempate ordinal por id — el ORDER BY sobre
    /// <c>DateTimeOffset</c> no es traducible por el proveedor SQLite, motor sandbox, mismo
    /// precedente de <see cref="ListPagedAsync"/>); los adjuntos, DESC (US-3).
    /// </summary>
    public async Task<Incident?> GetAsync(IncidentId incidentId, OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        Guid organization = organizationId;
        Guid id = incidentId;

        var incident = await dbContext.Incidents
            .FirstOrDefaultAsync(
                incident => incident.Id == incidentId && incident.OrganizationId == organizationId,
                cancellationToken);

        if (incident is null)
        {
            return null;
        }

        // Conversación de la raíz (entidad hija mapeada standalone, sin FK): se lee SIEMPRE
        // con tracking (Unchanged) para que el estampado de altas de
        // <see cref="SaveChangesAsync"/> distinga nuevas de ya persistidas, y se hidrata en la
        // colección privada `_comments` de Domain (AGENTS §2: las hijas solo vía raíz).
        var comments = await dbContext.IncidentComments
            .Where(comment => EF.Property<Guid>(comment, IncidentCommentConfiguration.IncidentIdShadowName) == id
                && EF.Property<Guid>(comment, IncidentCommentConfiguration.OrganizationIdShadowName) == organization)
            .ToListAsync(cancellationToken);

        if (comments.Count > 0)
        {
            comments.Sort(static (left, right) =>
            {
                var byCreatedAt = left.CreatedAt.CompareTo(right.CreatedAt);
                return byCreatedAt != 0 ? byCreatedAt : left.Id.Value.CompareTo(right.Id.Value);
            });

            IncidentCommentCollection.Hydrate(incident, comments);
        }

        // Adjuntos de la raíz (008, entidad hija mapeada standalone, sin FK): misma mecánica que
        // la conversación — lectura SIEMPRE con tracking (Unchanged) para que el estampado de
        // altas de <see cref="SaveChangesAsync"/> distinga nuevas de ya persistidas, e
        // hidratación de la colección privada `_attachments` de Domain (AGENTS §2). Orden DESC
        // por CreatedAt con desempate ordinal por id DESC: el listado del detalle es «más
        // recientes primero» (008 US-3, mismo desempate determinista que Application aplica).
        // El ORDER BY sobre DateTimeOffset no es traducible por el proveedor SQLite (motor
        // sandbox, mismo precedente de <see cref="ListPagedAsync"/>): se materializa y se
        // ordena en memoria.
        var attachments = await dbContext.Attachments
            .Where(attachment => EF.Property<Guid>(attachment, AttachmentConfiguration.IncidentIdShadowName) == id
                && EF.Property<Guid>(attachment, AttachmentConfiguration.OrganizationIdShadowName) == organization)
            .ToListAsync(cancellationToken);

        if (attachments.Count > 0)
        {
            attachments.Sort(static (left, right) =>
            {
                var byCreatedAt = right.CreatedAt.CompareTo(left.CreatedAt);
                return byCreatedAt != 0 ? byCreatedAt : right.Id.Value.CompareTo(left.Id.Value);
            });

            AttachmentCollection.Hydrate(incident, attachments);
        }

        return incident;
    }

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Incidents
            .CountAsync(incident => incident.OrganizationId == organizationId, cancellationToken);

    /// <summary>
    /// Página del tenant (US-2, fix F-01): ordena ANTES de <c>Skip</c>/<c>Take</c> por
    /// <c>Reference</c> DESC, de modo que la PERTENENCIA de página deja de depender del orden
    /// físico del motor y respeta el orden US-2 («más nuevas primero») sobre la lista completa
    /// del tenant. Application (T2) mantiene su orden defensivo en memoria
    /// (<c>CreatedAt</c> DESC + desempate ordinal por <c>Reference</c>) para la presentación
    /// DENTRO de cada página.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por qué la clave SQL es <c>Reference</c> y no <c>CreatedAt</c></b>: la paginación SQL
    /// exige un orden TOTAL estable y traducible por TODOS los motores (AGENTS §4 agnóstico).
    /// El <c>ORDER BY</c> sobre una columna <c>DateTimeOffset</c> NO es traducible por el
    /// proveedor SQLite (limitación de EF Core, evidenciada en batería offline; mismo
    /// precedente documentado en <c>EfOrganizationRepository.ListMembersAsync</c> y
    /// <c>EfRefreshTokenStore</c>) y cualquier función de fecha específica queda prohibida.
    /// <c>Reference</c> es la clave portable equivalente: (1) es ESTRICTAMENTE creciente en el
    /// orden de creación por tenant (contador atómico D1, <c>EfReferenceCounter</c>); (2) el
    /// índice único <c>(OrganizationId, Reference)</c> la convierte en orden total sin empates;
    /// (3) su formato uniforme (<c>INC-</c> + dígitos con ceros a la izquierda, longitud fija)
    /// hace que la comparación del motor con su collation por defecto produzca el MISMO orden
    /// que la ordinal usada en memoria — sin SQL crudo ni funciones de motor.
    /// </para>
    /// <para>
    /// <b>Equivalencia con el orden declarado (T2)</b>: siempre que reloj y orden de creación
    /// coinciden (un solo nodo, y todos los entornos de prueba), <c>Reference</c> DESC
    /// ≡ <c>CreatedAt</c> DESC. Con sesgo de reloj entre nodos, <c>Reference</c> DESC sigue la
    /// SECUENCIA REAL de creación (el contador), al menos tan fiel al US-2 como el reloj de
    /// pared. Si un diseño futuro exigiera que la clave SQL sea <c>CreatedAt</c>, requeriría un
    /// cambio de esquema (conversión a ticks) — decisión pendiente del orquestador, fuera del
    /// alcance mínimo de este fix.
    /// </para>
    /// <para>
    /// El índice <c>IX_Incidents_OrganizationId_CreatedAt</c> cubre el filtro del tenant; el
    /// orden puede requerir un sort del motor (aceptable a este volumen).
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Incident>> ListPagedAsync(
        OrganizationId organizationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => await dbContext.Incidents
            .Where(incident => incident.OrganizationId == organizationId)
            .OrderByDescending(incident => incident.Reference)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(Incident incident, CancellationToken cancellationToken = default)
        => await dbContext.Incidents.AddAsync(incident, cancellationToken);

    /// <summary>
    /// Único commit del caso de uso. Cierra con commit la transacción abierta por el contador
    /// (ver remarks — árbol transaccional). Ante violación del índice único de referencias lanza
    /// <see cref="ReferenceConflictException"/> tras deshacer la transacción completa; ante
    /// cualquier otro fallo de persistencia deshace también la transacción ambiental (higiene:
    /// el contexto scoped no queda con una transacción a medio abrir) y propaga la original.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 007: antes del save se ESTAMPAN las hijas nuevas de la conversación; 008 añade las hijas
    /// nuevas de los adjuntos (<see cref="StageNewChildren"/>): las hijas creadas vía raíz
    /// (<c>Incident.AddComment</c>/<c>Incident.AddAttachment</c>) llegan sin propiedades de
    /// enlace (shadow) y sin relación EF — aquí se les fija <c>IncidentId</c>/<c>OrganizationId</c>
    /// SIEMPRE desde la raíz propietaria del tenant (jamás de datos externos) y se dan de alta.
    /// Una hija ya cargada (tracked Unchanged) no se re-alta.
    /// </para>
    /// </remarks>
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        StageNewChildren();

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // Desacople de altas pendientes SOLO si el conflicto es de unicidad (patrón de 005);
            // cualquier otro error sube con el change tracker intacto.
            var translated = IncidentUniqueViolationTranslator.TryTranslate(dbContext, exception);

            await RollbackAmbientTransactionAsync(cancellationToken);

            if (translated)
            {
                throw new ReferenceConflictException(exception);
            }

            throw;
        }

        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            await transaction.DisposeAsync();
        }
    }

    private async Task RollbackAmbientTransactionAsync(CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// Alta de las hijas nuevas de la raíz (007 US-3 conversación; 008 US-1 adjuntos —
    /// integridad lógica sin FK, plan §4): las hijas añadidas vía <c>Incident.AddComment</c>/
    /// <c>Incident.AddAttachment</c> llegan SIN relación EF (la navegación está excluida del
    /// modelo) y SIN propiedades de enlace (shadow). Se recorren las raíces tracked del
    /// contexto y toda hija DETACHED se estampa con <c>IncidentId</c>/<c>OrganizationId</c>
    /// tomados SIEMPRE de la raíz propietaria (jamás de un valor externo — AGENTS §15) y se
    /// marca Added. Las hijas cargadas por <see cref="GetAsync"/> están tracked (Unchanged) y
    /// no se re-alta; los comentarios y adjuntos no mutan ni se borran (sin edición/borrado —
    /// fuera de alcance). El barrido corre con el detector de cambios desactivado (ver cuerpo:
    /// re-entrada del EntityReferenceMap).
    /// </summary>
    private void StageNewChildren()
    {
        // El barrido del tracker corre con el DETECTOR DE CAMBIOS DESACTIVADO y restaurado
        // SIEMPRE (higiene del contexto scoped): sin este apagado, Entries<Incident>() fuerza
        // un DetectChanges que, ante una raíz Added con hijas detached en su colección (la
        // conversación/adjuntos NO son navegaciones mapeadas), re-entra en el EntityReferenceMap
        // del change tracker y revienta con «Collection was modified» (evidenciado en la
        // batería offline de 007). Con el detector desactivado la lectura del tracker y las
        // altas no compiten por el mapa de referencias; el estado del resto del agregado (la
        // raíz Modified/Added) ya está descubierto por las operaciones previas del contexto.
        var autoDetectChanges = dbContext.ChangeTracker.AutoDetectChangesEnabled;
        dbContext.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            foreach (var incidentEntry in dbContext.ChangeTracker.Entries<Incident>().ToList())
            {
                var incident = incidentEntry.Entity;

                foreach (var comment in incident.Comments.ToList())
                {
                    var commentEntry = dbContext.Entry(comment);
                    if (commentEntry.State != EntityState.Detached)
                    {
                        continue; // ya tracked (Unchanged cargado o Added estampado antes)
                    }

                    var added = dbContext.IncidentComments.Add(comment);
                    added.Property(IncidentCommentConfiguration.IncidentIdShadowName).CurrentValue =
                        incident.Id.Value;
                    added.Property(IncidentCommentConfiguration.OrganizationIdShadowName).CurrentValue =
                        incident.OrganizationId.Value;
                }

                foreach (var attachment in incident.Attachments.ToList())
                {
                    var attachmentEntry = dbContext.Entry(attachment);
                    if (attachmentEntry.State != EntityState.Detached)
                    {
                        continue; // ya tracked (Unchanged cargado o Added estampado antes)
                    }

                    var added = dbContext.Attachments.Add(attachment);
                    added.Property(AttachmentConfiguration.IncidentIdShadowName).CurrentValue =
                        incident.Id.Value;
                    added.Property(AttachmentConfiguration.OrganizationIdShadowName).CurrentValue =
                        incident.OrganizationId.Value;
                }
            }
        }
        finally
        {
            dbContext.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }
    }
}

/// <summary>
/// Hidratación de la colección privada <c>_comments</c> de la raíz <see cref="Incident"/>
/// (007 T3): la conversación es de solo lectura hacia fuera y el mapeo es standalone SIN
/// relación EF (integridad lógica, plan §4), de modo que la única vía de poner las hijas
/// cargadas dentro del agregado es el campo backing que Domain reserva para ellas (mismo
/// campo que EF usaría con <c>HasField</c> si la relación existiera). Reflejo acotado a UN
/// campo con verificación explícita: si Domain renombrase el campo, el fallo es claro en el
/// arranque del primer GetAsync (nunca un comentario silenciosamente perdido).
/// </summary>
internal static class IncidentCommentCollection
{
    private static readonly FieldInfo CommentsBackingField =
        typeof(Incident).GetField("_comments", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(
            "El campo '_comments' de Fixedfy.Domain.Ticketing.Incident no se encontró: contrato " +
            "del agregado 007 (colección privada de la raíz) roto — revisar Domain.Ticketing.");

    /// <summary>Añade las hijas ya persistidas (ordenadas por CreatedAt asc) a la raíz.</summary>
    /// <remarks>
    /// <para>
    /// <b>DB-005 (spec 017)</b>: dedup por <c>Id</c> antes del <c>AddRange</c>. Un segundo
    /// <c>GetAsync</c> de la MISMA raíz en el mismo scope re-lee las hijas persistidas (tracked,
    /// mismas instancias) y las hidrataría OTRA VEZ en <c>_comments</c> (la colección privada no es
    /// una navegación EF, así que nada la sincroniza por identidad): la proyección del detalle
    /// duplicaría filas idénticas. Se añaden solo las hijas cuyo Id no esté ya en la colección;
    /// el orden de llegada se preserva (asc) y los ids son PK, por lo que el dedup no puede
    /// ocultar datos reales.
    /// </para>
    /// </remarks>
    public static void Hydrate(Incident incident, IReadOnlyList<IncidentComment> comments)
    {
        if (comments.Count == 0)
        {
            return;
        }

        var collection = (List<IncidentComment>)CommentsBackingField.GetValue(incident)!;
        var knownIds = new HashSet<Guid>(collection.Select(comment => comment.Id.Value));
        collection.AddRange(comments.Where(comment => knownIds.Add(comment.Id.Value)));
    }
}

/// <summary>
/// Hidratación de la colección privada <c>_attachments</c> de la raíz <see cref="Incident"/>
/// (008 T3): los adjuntos son de solo lectura hacia fuera y el mapeo es standalone SIN
/// relación EF (integridad lógica, plan §4), de modo que la única vía de poner las hijas
/// cargadas dentro del agregado es el campo backing que Domain reserva para ellas (mismo
/// campo que EF usaría con <c>HasField</c> si la relación existiera — mismo patrón acotado de
/// <see cref="IncidentCommentCollection"/>). Reflejo acotado a UN campo con verificación
/// explícita: si Domain renombrase el campo, el fallo es claro en el arranque del primer
/// GetAsync (nunca un adjunto silenciosamente perdido).
/// </summary>
internal static class AttachmentCollection
{
    private static readonly FieldInfo AttachmentsBackingField =
        typeof(Incident).GetField("_attachments", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(
            "El campo '_attachments' de Fixedfy.Domain.Ticketing.Incident no se encontró: contrato " +
            "del agregado 008 (colección privada de la raíz) roto — revisar Domain.Ticketing.");

    /// <summary>Añade las hijas ya persistidas (ordenadas por CreatedAt DESC) a la raíz.</summary>
    /// <remarks>
    /// <para>
    /// <b>DB-005 (spec 017)</b>: mismo dedup por <c>Id</c> que <see cref="IncidentCommentCollection.Hydrate"/>
    /// — el doble <c>GetAsync</c> en el mismo scope no duplica los adjuntos hidratados.
    /// </para>
    /// </remarks>
    public static void Hydrate(Incident incident, IReadOnlyList<Attachment> attachments)
    {
        if (attachments.Count == 0)
        {
            return;
        }

        var collection = (List<Attachment>)AttachmentsBackingField.GetValue(incident)!;
        var knownIds = new HashSet<Guid>(collection.Select(attachment => attachment.Id.Value));
        collection.AddRange(attachments.Where(attachment => knownIds.Add(attachment.Id.Value)));
    }
}
