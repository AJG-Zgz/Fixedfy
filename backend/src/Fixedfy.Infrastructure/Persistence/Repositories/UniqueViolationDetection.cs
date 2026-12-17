using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Reconocimiento de la violación de unicidad del motor ACTIVO sin SQL crudo (AGENTS §4). Es el
/// mismo patrón de <c>TaxonomyUniqueViolationTranslator</c> (spec 005) y
/// <c>EfOrganizationRepository</c> (003): SQL Server 2601/2627, Postgres SQLSTATE 23505 y
/// Sqlite código 19 (SQLITE_CONSTRAINT). Búsqueda recursiva por el árbol de inner exceptions
/// (los motores pueden envolver la víctima en <see cref="DbUpdateException"/>).
/// </summary>
/// <remarks>
/// Compartido por <see cref="EfIncidentRepository"/> (índice único
/// <c>(OrganizationId, Reference)</c>) y <see cref="EfReferenceCounter"/> (PK del contador en el
/// upsert). Cualquier otro error NO se clasifica como unicidad: se propaga intacto.
/// </remarks>
internal static class UniqueViolationDetection
{
    /// <summary>
    /// Reconoce si la excepción (recorriendo inner exceptions) es una violación de unicidad del
    /// motor activo, y expone la señal de restricción que reporta (nombre del índice/constraint,
    /// o el mensaje con las columnas en Sqlite).
    /// </summary>
    public static bool IsUniqueViolation(Exception? exception, out string constraint)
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
                // ("UNIQUE constraint failed: Incidents.OrganizationId, Incidents.Reference").
                constraint = sqliteException.Message;
                return true;
            case { InnerException: not null }:
                return IsUniqueViolation(exception.InnerException, out constraint);
            default:
                constraint = string.Empty;
                return false;
        }
    }

    /// <summary>Sobrecarga sin señal de restricción (solo el veredicto).</summary>
    public static bool IsUniqueViolation(Exception? exception) => IsUniqueViolation(exception, out _);
}
