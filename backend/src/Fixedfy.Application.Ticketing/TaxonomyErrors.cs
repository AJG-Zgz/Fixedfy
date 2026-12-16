using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Ticketing;

/// <summary>
/// Códigos de error del contexto Ticketing para la taxonomía (spec 005). Los usa la API (T4) para
/// mapear <c>Result</c> fallidos a <c>ProblemDetails</c> con la extensión <c>code</c>.
/// </summary>
/// <remarks>
/// <para>
/// Notas de enrutado HTTP para T4 (contrato spec §5):
/// <list type="bullet">
/// <item><see cref="CategoryDuplicateName"/>/<see cref="PriorityDuplicateName"/> → <c>409</c>
/// con código ProblemDetails <c>CategoryDuplicateName</c>/<c>PriorityDuplicateName</c>.</item>
/// <item><see cref="CategoryNotFound"/>/<see cref="PriorityNotFound"/> → <c>404</c> IDÉNTICO para
/// id inexistente y cross-tenant (sin oráculo de existencia, US-4).</item>
/// <item>El límite NO vive aquí: <c>TaxonomyRules.EnsureWithinLimit</c> (Domain, T1) devuelve el
/// error <c>Taxonomy.LimitExceeded</c>, que el handler propaga tal cual — fuente única. T4 lo
/// mapea a <c>422</c> con código <c>TaxonomyLimitExceeded</c>.</item>
/// <item><see cref="NoTenantContext"/> es defensa en profundidad (la puerta de sesión de Api
/// nunca deja pasar peticiones sin tenant resuelto): T4 lo trata como <c>403</c> si algún día
/// alcanza la capa de casos de uso.</item>
/// </list>
/// </para>
/// </remarks>
public static class TaxonomyErrors
{
    /// <summary>US-4: 404 uniforme — id inexistente y de otro tenant devuelven el MISMO error.</summary>
    public static readonly Error CategoryNotFound =
        new("Category.NotFound", "Category not found");

    /// <summary>US-3/US-4: el <c>NameKey</c> ya existe en el tenant (índice único; 409).</summary>
    public static readonly Error CategoryDuplicateName =
        new("Category.DuplicateName", "A category with that name already exists");

    /// <summary>US-4: 404 uniforme — id inexistente y de otro tenant devuelven el MISMO error.</summary>
    public static readonly Error PriorityNotFound =
        new("Priority.NotFound", "Priority not found");

    /// <summary>US-3/US-4: el <c>NameKey</c> ya existe en el tenant (índice único; 409).</summary>
    public static readonly Error PriorityDuplicateName =
        new("Priority.DuplicateName", "A priority with that name already exists");

    /// <summary>
    /// Defensa en profundidad (AGENTS §15): <c>ITenantContext</c> sin tenant resuelto. En
    /// producción la política de sesión de Api lo impide antes de llegar aquí.
    /// </summary>
    public static readonly Error NoTenantContext =
        new("Ticketing.NoTenantContext", "No tenant context is resolved for the request");
}
