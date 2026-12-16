using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="Priority"/> (spec 005, tarea T3). Mismo patrón,
/// mismas garantías y misma transacción compartida que <see cref="EfCategoryRepository"/>:
/// parámetro <paramref name="organizationId"/> como segunda barrera junto al filtro global de
/// la convención, sin <c>IgnoreQueryFilters</c>, un commit por caso de uso y traducción de la
/// violación del índice único <c>(OrganizationId, NameKey)</c> a
/// <see cref="PriorityNameConflictException"/> (H13) según
/// <see cref="TaxonomyUniqueViolationTranslator"/>.
/// </summary>
/// <remarks>
/// La semilla de prioridades es INDEPENDIENTE de la de categorías (US-1): el lote de este repo
/// solo contiene prioridades, aunque el contexto compartido pueda llevar entidades de otros
/// agregados de la petición (la discriminación del traductor es por índice/entidad, ver
/// XML-doc del traductor).
/// </remarks>
public sealed class EfPriorityRepository(FixedfyDbContext dbContext) : IPriorityRepository
{
    public Task<Priority?> GetAsync(PriorityId priorityId, OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Priorities
            .FirstOrDefaultAsync(
                priority => priority.Id == priorityId && priority.OrganizationId == organizationId,
                cancellationToken);

    public Task<Priority?> GetByNameKeyAsync(OrganizationId organizationId, string nameKey, CancellationToken cancellationToken = default)
        => dbContext.Priorities
            .FirstOrDefaultAsync(
                priority => priority.OrganizationId == organizationId && priority.NameKey == nameKey,
                cancellationToken);

    /// <summary>
    /// Lista completa del tenant (activas e inactivas, US-2). Sin <c>OrderBy</c>: el orden de
    /// presentación (SortOrder y luego NameKey) lo fija Application (contrato del puerto).
    /// </summary>
    public async Task<IReadOnlyList<Priority>> ListAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => await dbContext.Priorities
            .Where(priority => priority.OrganizationId == organizationId)
            .ToListAsync(cancellationToken);

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Priorities
            .CountAsync(priority => priority.OrganizationId == organizationId, cancellationToken);

    public async Task AddAsync(Priority priority, CancellationToken cancellationToken = default)
        => await dbContext.Priorities.AddAsync(priority, cancellationToken);

    public async Task AddRangeAsync(IReadOnlyList<Priority> priorities, CancellationToken cancellationToken = default)
        => await dbContext.Priorities.AddRangeAsync(priorities, cancellationToken);

    /// <inheritdoc cref="EfCategoryRepository.SaveChangesAsync" path="/summary"/>
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            TaxonomyUniqueViolationTranslator.TryTranslate(dbContext, exception);
            throw;
        }
    }
}
