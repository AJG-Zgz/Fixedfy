using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Traducción de la violación del índice único <c>(OrganizationId, NameKey)</c> de las tablas de
/// la taxonomía (spec 005, H13/regla 2) a las excepciones tipadas del puerto:
/// <see cref="CategoryNameConflictException"/> / <see cref="PriorityNameConflictException"/>.
/// Compartido por <see cref="EfCategoryRepository"/> y <see cref="EfPriorityRepository"/> porque
/// ambos comparten el <c>DbContext</c> scoped y el lote de un <c>SaveChanges</c> puede contener
/// entidades de cualquiera de las dos tablas.
/// </summary>
/// <remarks>
/// <para>
/// <b>Estrategia de discriminación (documentada por contrato del puerto):</b>
/// </para>
/// <list type="number">
/// <item>
/// Reconocimiento de la violación de unicidad del motor ACTIVO sin SQL crudo (mismo patrón de
/// <c>EfOrganizationRepository</c>, spec 003): SQL Server 2601/2627 (el mensaje incluye el
/// nombre del índice), Postgres SQLSTATE 23505 (<see cref="NpgsqlException.ConstraintName"/>)
/// y Sqlite (código 19; el mensaje enumera las columnas). La búsqueda es recursiva por el
/// árbol de inner exceptions (los motores pueden envolver la víctima en
/// <see cref="DbUpdateException"/>). Cualquier otro error NO se traduce: se propaga intacto.
/// </item>
/// <item>
/// ¿De qué tabla es la violación? Primera señal PORTABLE: el nombre del índice único implicado
/// (<c>UX_Categories_OrganizationId_NameKey</c> / <c>UX_Priorities_OrganizationId_NameKey</c>)
/// dentro del mensaje/constraint reportado por el motor (SQL Server y Postgres lo incluyen;
/// Sqlite enumera columnas, de ahí la segunda señal). Segunda señal AGNÓSTICA: el TIPO de las
/// entidades en <see cref="DbUpdateException.Entries"/> del save fallido — el lote que viola el
/// índice contiene (al menos) una entidad de la tabla en conflicto. Si la señal es ambigua o
/// mixta, la excepción ORIGINAL se propaga sin traducir (jamás se reclasifica un 500).
/// </item>
/// </list>
/// <para>
/// Antes de lanzar, se DESACOPLAN del change tracker todas las entidades en estado
/// <c>Added</c> (patrón de 003): el save fue UNA transacción con rollback íntegro, así que
/// ninguna entidad pendiente debe reinsertarse; el <c>SaveChanges</c> posterior del pipeline de
/// auditoría (comparte el contexto scoped) no re-ejecutaría los INSERT rechazados.
/// </para>
/// </remarks>
internal static class TaxonomyUniqueViolationTranslator
{
    /// <summary>Traduce la excepción si es una violación de unicidad de la taxonomía.</summary>
    /// <returns>
    /// <see langword="true"/> si lanzó la excepción de conflicto tipada;
    /// <see langword="false"/> si no era una violación de unicidad reconocible (el llamador
    /// propaga la original).
    /// </returns>
    public static bool TryTranslate(FixedfyDbContext dbContext, DbUpdateException exception)
    {
        if (!TryGetUniqueViolation(exception, out var constraint))
        {
            return false;
        }

        // Rollback íntegro del save: nada del lote se confirmó. Desacoplar TODAS las altas
        // pendientes para que ningún SaveChanges posterior del contexto compartido reintente
        // INSERTs ya rechazados (patrón H3/H13 de 003).
        foreach (var entry in dbContext.ChangeTracker.Entries()
                     .Where(tracked => tracked.State == EntityState.Added))
        {
            entry.State = EntityState.Detached;
        }

        if (IsCategoryViolation(exception, constraint))
        {
            throw new CategoryNameConflictException(exception);
        }

        if (IsPriorityViolation(exception, constraint))
        {
            throw new PriorityNameConflictException(exception);
        }

        // Señal ambigua/mixta: NO se traduce (el conflicto podría pertenecer a otra tabla);
        // la excepción original sube intacta.
        return false;
    }

    private static bool IsCategoryViolation(DbUpdateException exception, string constraint) =>
        constraint.Contains("UX_Categories_", StringComparison.OrdinalIgnoreCase)
        || constraint.Contains("Categories.NameKey", StringComparison.OrdinalIgnoreCase)
        || (exception.Entries?.Count > 0 && exception.Entries.All(entry => entry.Entity is Category));

    private static bool IsPriorityViolation(DbUpdateException exception, string constraint) =>
        constraint.Contains("UX_Priorities_", StringComparison.OrdinalIgnoreCase)
        || constraint.Contains("Priorities.NameKey", StringComparison.OrdinalIgnoreCase)
        || (exception.Entries?.Count > 0 && exception.Entries.All(entry => entry.Entity is Priority));

    /// <summary>
    /// Reconoce la violación de unicidad del motor ACTIVO sin SQL crudo (mismos códigos que
    /// <c>EfOrganizationRepository</c>, spec 003): SQL Server 2601/2627, Postgres SQLSTATE
    /// 23505, Sqlite código 19 (SQLITE_CONSTRAINT; sandbox). Búsqueda recursiva por el árbol de
    /// inner exceptions.
    /// </summary>
    private static bool TryGetUniqueViolation(Exception? exception, out string constraint)
    {
        switch (exception)
        {
            case SqlException sqlException when sqlException.Number is 2601 or 2627:
                constraint = sqlException.Message;
                return true;
            case PostgresException postgresException when postgresException.SqlState == "23505":
                constraint = postgresException.ConstraintName ?? postgresException.MessageText;
                return true;
            case Microsoft.Data.Sqlite.SqliteException sqliteException
                when sqliteException.SqliteErrorCode == 19:
                // SQLITE_CONSTRAINT: el mensaje enumera las columnas del índice
                // ("UNIQUE constraint failed: Categories.OrganizationId, Categories.NameKey").
                constraint = sqliteException.Message;
                return true;
            case { InnerException: not null }:
                return TryGetUniqueViolation(exception.InnerException, out constraint);
            default:
                constraint = string.Empty;
                return false;
        }
    }
}
