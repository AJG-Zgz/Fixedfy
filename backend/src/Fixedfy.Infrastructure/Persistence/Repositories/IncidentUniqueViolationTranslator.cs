using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Traducción de la violación del índice único <c>(OrganizationId, Reference)</c> de la tabla
/// <c>Incidents</c> (spec 006, D1/regla 2) a <see cref="ReferenceConflictException"/> (puerto de
/// Application.Ticketing). Misma estrategia de discriminación del
/// <see cref="TaxonomyUniqueViolationTranslator"/> de 005:
/// <list type="number">
/// <item>
/// Señal PORTABLE: el nombre del índice único implicado
/// (<c>UX_Incidents_OrganizationId_Reference</c>) o de sus columnas
/// (<c>Incidents.Reference</c>, como lo enumera Sqlite) dentro del mensaje/constraint reportado
/// por el motor (SQL Server y Postgres lo incluyen).
/// </item>
/// <item>
/// Señal AGNÓSTICA: el TIPO de las entidades en <see cref="DbUpdateException.Entries"/> del save
/// fallido — el lote que viola el índice contiene (al menos) una entidad
/// <see cref="Fixedfy.Domain.Ticketing.Incident"/>. Si la señal es ambigua o mixta, la
/// excepción ORIGINAL se propaga sin traducir (jamás se reclasifica un 500).
/// </item>
/// </list>
/// <para>
/// Antes de lanzar se DESACOPLAN del change tracker todas las entidades en estado
/// <c>Added</c> (patrón H3/H13 de 003/005): el save fue UNA transacción con rollback íntegro —
/// incluido el incremento del contador, que la misma transacción deshace (D1) — de modo que el
/// save posterior del pipeline no re-ejecute los INSERT rechazados.
/// </para>
/// </summary>
internal static class IncidentUniqueViolationTranslator
{
    /// <summary>
    /// Traduce la excepción si es una violación de unicidad del índice de referencias.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> si el conflicto pertenece al índice
    /// <c>(OrganizationId, Reference)</c> (el llamador lanza
    /// <see cref="ReferenceConflictException"/>); <see langword="false"/> si no era una
    /// violación de unicidad reconocible de esta tabla (el llamador propaga la original).
    /// </returns>
    public static bool TryTranslate(FixedfyDbContext dbContext, DbUpdateException exception)
    {
        if (!UniqueViolationDetection.IsUniqueViolation(exception, out var constraint))
        {
            return false;
        }

        // Rollback íntegro del save: nada del lote se confirmó (el contador lo deshace la MISMA
        // transacción, D1). Desacoplar TODAS las altas pendientes para que ningún SaveChanges
        // posterior del contexto compartido reintente INSERTs ya rechazados (patrón de 005).
        foreach (var entry in dbContext.ChangeTracker.Entries()
                     .Where(tracked => tracked.State == EntityState.Added))
        {
            entry.State = EntityState.Detached;
        }

        return IsIncidentViolation(exception, constraint);
    }

    private static bool IsIncidentViolation(DbUpdateException exception, string constraint) =>
        constraint.Contains("UX_Incidents_OrganizationId_Reference", StringComparison.OrdinalIgnoreCase)
        || constraint.Contains("Incidents.Reference", StringComparison.OrdinalIgnoreCase)
        || (exception.Entries?.Count > 0 && exception.Entries.All(entry => entry.Entity is Fixedfy.Domain.Ticketing.Incident));
}
