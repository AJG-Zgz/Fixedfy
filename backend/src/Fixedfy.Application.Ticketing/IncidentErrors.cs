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
}
