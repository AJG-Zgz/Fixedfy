using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Repositorio del agregado <see cref="Priority"/> (raíz de taxonomía, spec 005). Mismo patrón
/// y mismas garantías que <see cref="ICategoryRepository"/> (aislamiento por
/// <paramref name="organizationId"/>, un commit por caso de uso, índice único como árbitro
/// final de la unicidad, excepción traducida por Infrastructure). La semilla de prioridades es
/// INDEPENDIENTE de la de categorías (US-1).
/// </summary>
public interface IPriorityRepository
{
    /// <summary>
    /// Lookup por id DENTRO de la organización (null si no existe o es de otro tenant). Sin hijos.
    /// </summary>
    Task<Priority?> GetAsync(PriorityId priorityId, OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lookup por <c>NameKey</c> normalizado DENTRO de la organización (precomprobación
    /// optimista de duplicados; árbitro final: índice único). El <paramref name="nameKey"/> viaja
    /// YA normalizado (forma <c>TaxonomyName.NameKey</c>).
    /// </summary>
    Task<Priority?> GetByNameKeyAsync(OrganizationId organizationId, string nameKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Entradas del tenant para la lista completa (US-2, activas e inactivas). Sin promesa de
    /// orden: Application ordena por <c>SortOrder</c> y luego <c>NameKey</c>.
    /// </summary>
    Task<IReadOnlyList<Priority>> ListAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>Total de entradas del tenant (activas o no; base del límite de <c>TaxonomyRules</c>).</summary>
    Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>Pone en cola la creación (commit con <see cref="SaveChangesAsync"/>).</summary>
    Task AddAsync(Priority priority, CancellationToken cancellationToken = default);

    /// <summary>Pone en cola la semilla perezosa D3 COMPLETA (todo-o-nada, UNA transacción).</summary>
    Task AddRangeAsync(IReadOnlyList<Priority> priorities, CancellationToken cancellationToken = default);

    /// <summary>Único commit del caso de uso (transacción implícita o explícita de T3).</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Violación del índice único <c>(OrganizationId, NameKey)</c> de la tabla de prioridades
/// durante el guardado (H13). Mismo contrato que <see cref="CategoryNameConflictException"/>:
/// la traducción vive en Infrastructure (T3); Application relea (semilla idempotente) o
/// devuelve <c>PriorityDuplicateName</c>.
/// </summary>
public sealed class PriorityNameConflictException : Exception
{
    public PriorityNameConflictException(Exception innerException)
        : base("A priority with the same NameKey already exists for the organization (unique index violation)", innerException)
    {
    }
}
