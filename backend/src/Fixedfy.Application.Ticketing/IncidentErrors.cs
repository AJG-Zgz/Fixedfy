using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Ticketing;

/// <summary>
/// Códigos de error del contexto Ticketing para incidencias (spec 006). Los usa la API (T4) para
/// mapear <c>Result</c> fallidos a <c>ProblemDetails</c> con la extensión <c>code</c>.
/// </summary>
/// <remarks>
/// <para>
/// Notas de enrutado HTTP para T4 (contrato spec §5):
/// <list type="bullet">
/// <item><see cref="InvalidCategory"/>/<see cref="InvalidPriority"/> → <c>422</c> IDÉNTICO para
/// id inexistente, de otro tenant o inactivo (sin oráculo de existencia, D6/US-1).</item>
/// <item><see cref="NotFound"/> → <c>404</c> IDÉNTICO para id inexistente y cross-tenant
/// (sin oráculo, US-3).</item>
/// <item><see cref="ReferenceConflict"/> → <c>500</c>: solo es alcanzable si el árbitro del
/// contador atómico (T3) falla de forma sostenida — es señal de defecto, no un caso de negocio.</item>
/// <item><see cref="NoTenantContext"/> es defensa en profundidad (la puerta de sesión de Api nunca
/// deja pasar peticiones sin tenant resuelto): T4 lo trata como <c>403</c> si algún día alcanza la
/// capa de casos de uso (patrón de <see cref="TaxonomyErrors"/>).</item>
/// <item>Los errores de FORMA (<c>Incident.InvalidTitle</c>, <c>Incident.InvalidDescription</c>,
/// <c>Incident.InvalidReference</c> — códigos de Domain de T1 que <c>Incident.Create</c> devuelve
/// tal cual) → <c>400</c>: el validador FluentValidation de Application los anticipa como primera
/// línea; el Domain los revalida como invariante.</item>
/// <item>Los errores <c>Reference.CounterNegative</c>/<c>Reference.CounterOverflow</c> (T1) solo
/// son alcanzables con un contador corrupto → <c>500</c> (señal de defecto).</item>
/// <item>La denegación de cuota NO es un <c>Error</c>: el handler lanza
/// <c>QuotaExceededException</c> (puerto de Application) y el mapeo existente de Api responde
/// <c>403</c> con <c>code: QuotaExceeded</c> (reuso, sin código nuevo).</item>
/// </list>
/// </para>
/// </remarks>
public static class IncidentErrors
{
    /// <summary>US-1/D6: 422 uniforme — inexistente, de otro tenant o inactiva devuelven el MISMO error.</summary>
    public static readonly Error InvalidCategory =
        new("Incident.InvalidCategory", "Category not found, inactive or not available");

    /// <summary>US-1/D6: 422 uniforme — inexistente, de otro tenant o inactiva devuelven el MISMO error.</summary>
    public static readonly Error InvalidPriority =
        new("Incident.InvalidPriority", "Priority not found, inactive or not available");

    /// <summary>US-3: 404 uniforme — id inexistente y de otro tenant devuelven el MISMO error.</summary>
    public static readonly Error NotFound =
        new("Incident.NotFound", "Incident not found");

    /// <summary>
    /// D1/US-1: el árbitro final de unicidad de referencia (índice único
    /// <c>(OrganizationId, Reference)</c>) no resolvió tras el máximo de reintentos
    /// (<see cref="Commands.CreateIncidentCommandHandler.MaxReferenceAttempts"/>) — 500, señal de bug.
    /// </summary>
    public static readonly Error ReferenceConflict =
        new("Incident.ReferenceConflict", "The incident reference could not be generated after repeated attempts");

    /// <summary>
    /// Defensa en profundidad (AGENTS §15): <c>ITenantContext</c> sin tenant resuelto. Alias del
    /// código compartido del contexto <c>Ticketing.NoTenantContext</c> (definido en
    /// <see cref="TaxonomyErrors"/> en 005; reuso sin duplicar el código).
    /// </summary>
    public static readonly Error NoTenantContext = TaxonomyErrors.NoTenantContext;

    // ---------------------------------------------------------------------
    // Errores del ciclo de vida (spec 007) — códigos NUEVOS que T4 mapea:
    // TransitionForbidden/AssignForbidden/InternalCommentForbidden → 403;
    // InvalidAssignee/EmptyAgentPool → 422; InvalidTargetStatus → 400;
    // ConcurrentTransition → 409 (código Incident.InvalidTransition, D5/D8).
    // ---------------------------------------------------------------------

    /// <summary>
    /// US-1/D2: 403 — el rol efectivo del actor (snapshot de membership de 003, vía
    /// <see cref="Ports.ITenantRoleReader"/>) NO habilita la arista pedida: solo Agent/TenantAdmin
    /// transicionan libremente; el Reporter solo confirma cierre y reabre
    /// (<c>Resolved→Closed</c>/<c>Resolved→Open</c>). La matriz de roles vive en Application por
    /// decisión ratificada: Domain no conoce roles y NO puede producir 403 por diseño (sigue
    /// siendo la segunda barrera fail-closed con su código de máquina).
    /// </summary>
    public static readonly Error TransitionForbidden =
        new("Incident.TransitionForbidden", "The actor is not allowed to perform this transition");

    /// <summary>US-2/D2: 403 — el actor carece del permiso <c>Incident:Assign</c> (segunda barrera; la primera es la política de Api).</summary>
    public static readonly Error AssignForbidden =
        new("Incident.AssignForbidden", "The actor is not allowed to assign incidents");

    /// <summary>US-3/D9: 403 — marcar <c>is-internal</c> sin el permiso <c>Incident:CommentInternal</c> (semántica de permiso, no de forma).</summary>
    public static readonly Error InternalCommentForbidden =
        new("Incident.InternalCommentForbidden", "The actor is not allowed to write internal comments");

    /// <summary>
    /// US-2: 422 UNIFORME — el assignee no es un miembro Agent/TenantAdmin ACTIVO del propio
    /// tenant (Reporter, inactivo, ajeno o Guid vacío): sin oráculo de membresía. Mismo código que
    /// el fail-closed de forma de Domain (<c>Incident.Assign</c>); Application lo usa cuando la
    /// validez de membresía falla ANTES de invocar Domain.
    /// </summary>
    public static readonly Error InvalidAssignee =
        new("Incident.InvalidAssignee", "Assignee must be an active Agent or TenantAdmin of the organization");

    /// <summary>US-2/D3: 422 — tenant sin Agents activos: el round-robin no tiene pool (los TenantAdmin se asignan manualmente, no por rotación).</summary>
    public static readonly Error EmptyAgentPool =
        new("Incident.EmptyAgentPool", "The organization has no active agents to assign");

    /// <summary>
    /// US-1: 400 — <c>TargetStatus</c> kebab-case fuera del catálogo (<c>open|in-progress|resolved|closed</c>).
    /// El validador FluentValidation lo anticipa (primera línea → 400 del pipeline); el handler lo
    /// re-verifica como defensa en profundidad (fail-closed).
    /// </summary>
    public static readonly Error InvalidTargetStatus =
        new("Incident.InvalidTargetStatus", "TargetStatus must be one of: open, in-progress, resolved, closed");

    /// <summary>
    /// US-1 (transiciones paralelas): 409 — el update condicional
    /// (<see cref="Ports.IIncidentStatusGuard.SaveWithStatusGuardAsync"/>) afectó 0 filas: otra
    /// petición cambió el estado bajo nosotros. El código es el MISMO <c>Incident.InvalidTransition</c>
    /// de la máquina D5 (T4 lo mapea a 409 por código; determinista y sin estado corrupto).
    /// </summary>
    public static readonly Error ConcurrentTransition =
        new("Incident.InvalidTransition", "The incident was modified concurrently; the transition was not applied");

    /// <summary>
    /// US-2 (asignaciones paralelas, spec 017/BE-INTEG-01): 409 — el update condicional
    /// (<see cref="Ports.IIncidentAssigneeGuard.SaveWithAssigneeGuardAsync"/>) afectó 0 filas:
    /// otra petición asignó el incidente bajo nosotros (la fila ya no estaba
    /// <c>AssignedTo IS NULL</c>). El código es el MISMO <c>Incident.AlreadyAssigned</c> del
    /// invariante de Domain D7 (T4 lo mapea a 409 por código; determinista y sin estado corrupto).
    /// </summary>
    public static readonly Error ConcurrentAssignment =
        new("Incident.AlreadyAssigned", "The incident was assigned concurrently; the assignment was not applied");
}
