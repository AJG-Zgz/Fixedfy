using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="Category"/> (spec 005, tarea T3). Mismo patrón que los
/// repos de 003: TODOS los repos comparten el <c>DbContext</c> scoped de la petición, de modo
/// que el conteo del límite (US-3), la puesta en cola de la semilla/creación y el
/// <see cref="SaveChangesAsync"/> final participan de UNA sola transacción implícita del
/// contexto compartido (boundary transaccional único, H3).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: cada método lleva el parámetro
/// <paramref name="organizationId"/> como segunda barrera junto al filtro global de la
/// convención (primera barrera, enraizado en <c>FixedfyDbContext.CurrentTenantId</c>). Las
/// consultas NO usan <c>IgnoreQueryFilters</c> (escáner H1). Una categoría de otro tenant es
/// indistinguible de una inexistente (ambas <see langword="null"/>) — sin oráculo
/// cross-tenant (US-4).
/// </para>
/// <para>
/// <b>Unicidad (regla 2)</b>: ante violación del índice único
/// <c>(OrganizationId, NameKey)</c> durante el guardado, la
/// <see cref="DbUpdateException"/> se traduce a <see cref="CategoryNameConflictException"/>
/// (discriminación por índice/entidad en
/// <see cref="TaxonomyUniqueViolationTranslator"/>); el handler relea (semilla idempotente
/// US-1) o responde <c>409 CategoryDuplicateName</c> — jamás un 500 (H13).
/// </para>
/// </remarks>
public sealed class EfCategoryRepository(FixedfyDbContext dbContext) : ICategoryRepository
{
    public Task<Category?> GetAsync(CategoryId categoryId, OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Categories
            .FirstOrDefaultAsync(
                category => category.Id == categoryId && category.OrganizationId == organizationId,
                cancellationToken);

    public Task<Category?> GetByNameKeyAsync(OrganizationId organizationId, string nameKey, CancellationToken cancellationToken = default)
        => dbContext.Categories
            .FirstOrDefaultAsync(
                category => category.OrganizationId == organizationId && category.NameKey == nameKey,
                cancellationToken);

    /// <summary>
    /// Lista completa del tenant (activas e inactivas, US-2). Sin <c>OrderBy</c>: el orden de
    /// presentación (NameKey) lo fija Application, determinista e independiente de collations
    /// del motor (dual-BD, contrato del puerto).
    /// </summary>
    public async Task<IReadOnlyList<Category>> ListAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => await dbContext.Categories
            .Where(category => category.OrganizationId == organizationId)
            .ToListAsync(cancellationToken);

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Categories
            .CountAsync(category => category.OrganizationId == organizationId, cancellationToken);

    public async Task AddAsync(Category category, CancellationToken cancellationToken = default)
        => await dbContext.Categories.AddAsync(category, cancellationToken);

    public async Task AddRangeAsync(IReadOnlyList<Category> categories, CancellationToken cancellationToken = default)
        => await dbContext.Categories.AddRangeAsync(categories, cancellationToken);

    /// <summary>
    /// Único commit del caso de uso (transacción implícita del contexto scoped compartido, que
    /// ya abarca el <see cref="CountAsync"/> del límite y el staging). Traducción del conflicto
    /// de unicidad según <see cref="TaxonomyUniqueViolationTranslator"/>; errores NO
    /// reconocidos se propagan intactos.
    /// </summary>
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
