using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Repositorio del agregado <see cref="Category"/> (raíz de taxonomía, spec 005). Patrón de los
/// puertos de Application.Identity: ninguna implementación expone <c>DbContext</c> a Application
/// (AGENTS §2) y cada método de guardado vacía el <b>mismo</b> contexto scoped compartido por
/// todos los repos de la petición. Sin detalles EF/LINQ de motor: la implementación vive en
/// Infrastructure (T3, tarea <c>AddTicketingTaxonomy</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §3/§15)</b>: TODOS los métodos exigen
/// <paramref name="organizationId"/> y solo alcanzan filas de ESA organización. Una entrada de
/// otro tenant es indistinguible de una inexistente (ambas devuelven <c>null</c>) — sin oráculo
/// de existencia cross-tenant (US-4). El filtro global EF (convención de 003) es la primera
/// barrera; el parámetro es la segunda: las implementaciones NO usan
/// <c>IgnoreQueryFilters</c>.
/// </para>
/// <para>
/// <b>Boundary transaccional</b> (H3, patrón de 003): cada caso de uso ejecuta EXACTAMENTE UN
/// <see cref="SaveChangesAsync"/> al final; <see cref="AddAsync"/>/<see cref="AddRangeAsync"/>
/// solo ponen en cola (change tracker). Para el caso de creación, el conteo del límite
/// (<see cref="CountAsync"/>), la puesta en cola y el <see cref="SaveChangesAsync"/> deben
/// participar de la MISMA transacción de base de datos (spec 005, US-3: el conteo se hace
/// dentro de la transacción para evitar carrera de límite) — T3 lo garantiza con el contexto
/// compartido / transacción explícita que decida.
/// </para>
/// <para>
/// <b>Unicidad (regla 2)</b>: el árbitro final ante carreras es el índice único
/// <c>(OrganizationId, NameKey)</c> de la tabla; ante violación durante el guardado, la
/// implementación traduce la excepción nativa del motor a
/// <see cref="CategoryNameConflictException"/> (jamás un 500, H13) para que el handler relea y
/// responda idempotentemente (semilla) o devuelva <c>CategoryDuplicateName</c>.
/// </para>
/// </remarks>
public interface ICategoryRepository
{
    /// <summary>
    /// Lookup por id DENTRO de la organización (null si no existe o es de otro tenant). Sin hijos
    /// (el agregado no tiene entidades hijas).
    /// </summary>
    Task<Category?> GetAsync(CategoryId categoryId, OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lookup por <c>NameKey</c> normalizado DENTRO de la organización (precomprobación
    /// optimista de duplicados US-3/US-4; el árbitro final ante carreras sigue siendo el índice
    /// único). El <paramref name="nameKey"/> viaja YA normalizado (trim + mayúsculas
    /// invariantes, forma <c>TaxonomyName.NameKey</c>).
    /// </summary>
    Task<Category?> GetByNameKeyAsync(OrganizationId organizationId, string nameKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Entradas del tenant para la lista completa (US-2: activas e inactivas). Sin promesa de
    /// orden: el ORDEN de presentación lo fija Application (NameKey para categorías;
    /// SortOrder y luego NameKey para prioridades), determinista e independiente de
    /// collations del motor (dual-BD).
    /// </summary>
    Task<IReadOnlyList<Category>> ListAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>Total de entradas del tenant (activas o no; base del límite de <c>TaxonomyRules</c>).</summary>
    Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>Pone en cola la creación (commit con <see cref="SaveChangesAsync"/>).</summary>
    Task AddAsync(Category category, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pone en cola la semilla perezosa D3 COMPLETA (todo-o-nada: el caso de uso materializa los
    /// <c>TaxonomyDefaults</c> y persiste el juego entero en UNA transacción).
    /// </summary>
    Task AddRangeAsync(IReadOnlyList<Category> categories, CancellationToken cancellationToken = default);

    /// <summary>Único commit del caso de uso (transacción implícita o explícita de T3).</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Violación del índice único <c>(OrganizationId, NameKey)</c> de la tabla de categorías durante
/// el guardado (H13): carrera de la semilla perezosa (dos GET paralelos sobre un tenant vacío,
/// US-1) o de dos creaciones concurrentes con el mismo nombre. La traducción desde
/// <c>DbUpdateException</c> vive en Infrastructure (T3, test dual-BD); Application solo captura
/// este tipo para releer (semilla idempotente) o devolver <c>CategoryDuplicateName</c>.
/// </summary>
public sealed class CategoryNameConflictException : Exception
{
    public CategoryNameConflictException(Exception innerException)
        : base("A category with the same NameKey already exists for the organization (unique index violation)", innerException)
    {
    }
}
