using System.Data.Common;

namespace Fixedfy.Infrastructure.Tests.TestSupport;

/// <summary>
/// Inserción AGNÓSTICA (System.Data.Common: <c>DbCommand</c> + parámetros con nombre, valores CLR)
/// de filas del ESQUEMA PRE-004 (tras <c>RemoveUserTenantId</c>, antes de
/// <c>AddTwoFactorAndRetention</c>). La usan SOLO las baterías del backfill S-04 para simular una
/// base desplegada pre-004 con memberships ya Desactivadas. Sin SQL de motor: los nombres de
/// columna no son palabras reservadas y los tipos (Guid, string, bool, int, DateTimeOffset) los
/// traduce el ADO de cada proveedor (Postgres/SQL Server/Sqlite).
/// </summary>
/// <remarks>
/// BE-05/T6 (dual-BD REAL en motores, hallazgo de la primera ejecución): los identificadores de
/// TABLA van ENTRECOMILLADOS con comillas dobles — EF crea las tablas con el nombre PascalCase
/// del modelo en TODOS los proveedores; sin comillas, Postgres los dobla a minúsculas
/// (<c>relation "organizations" does not exist</c>) mientras SQL Server (colación
/// case-insensitive) los aceptaba. Las comillas dobles son SQL estándar y válidas en
/// Postgres, SQL Server (QUOTED_IDENTIFIER ON por defecto en ADO.NET) y SQLite.
/// </remarks>
public static class Pre004RawSchemaSeeder
{
    public static void InsertUser(DbConnection connection, Guid userId, string email)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "Users" ("Id", "Email", "PasswordHash", "IsActive", "AccessFailedCount", "CreatedAt")
            VALUES (@Id, @Email, @PasswordHash, @IsActive, @AccessFailedCount, @CreatedAt)
            """;
        AddParameter(command, "@Id", userId);
        AddParameter(command, "@Email", email);
        AddParameter(command, "@PasswordHash", "hash");
        AddParameter(command, "@IsActive", true);
        AddParameter(command, "@AccessFailedCount", 0);
        AddParameter(command, "@CreatedAt", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        command.ExecuteNonQuery();
    }

    public static void InsertOrganization(DbConnection connection, Guid organizationId, string slug)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "Organizations" ("Id", "Name", "Slug", "IsActive", "CreatedAt")
            VALUES (@Id, @Name, @Slug, @IsActive, @CreatedAt)
            """;
        AddParameter(command, "@Id", organizationId);
        AddParameter(command, "@Name", "Pre 004 Org");
        AddParameter(command, "@Slug", slug);
        AddParameter(command, "@IsActive", true);
        AddParameter(command, "@CreatedAt", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Membership pre-004 con el estado dado (<c>Deactivated</c> para el backfill S-04,
    /// <c>Active</c> como control negativo). Sin <c>DeactivatedAt</c>: la columna aún no existe.
    /// </summary>
    public static void InsertMembership(
        DbConnection connection,
        Guid membershipId,
        Guid organizationId,
        Guid userId,
        string status)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "Memberships" ("Id", "OrganizationId", "UserId", "Role", "Status", "PasswordChangeRequired", "CreatedAt", "ActivatedAt")
            VALUES (@Id, @OrganizationId, @UserId, @Role, @Status, @PasswordChangeRequired, @CreatedAt, @ActivatedAt)
            """;
        AddParameter(command, "@Id", membershipId);
        AddParameter(command, "@OrganizationId", organizationId);
        AddParameter(command, "@UserId", userId);
        AddParameter(command, "@Role", "TenantAdmin");
        AddParameter(command, "@Status", status);
        AddParameter(command, "@PasswordChangeRequired", false);
        AddParameter(command, "@CreatedAt", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        AddParameter(command, "@ActivatedAt", new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        command.ExecuteNonQuery();
    }

    /// <summary>Registro de auditoría HISTÓRICO (pre-004): sin metadatos de red.</summary>
    public static void InsertAuditLog(DbConnection connection, Guid id, Guid tenantId, string action)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "AuditLogs" ("Id", "TenantId", "ActorId", "Action", "Entity", "EntityId", "Diff", "OccurredAt")
            VALUES (@Id, @TenantId, @ActorId, @Action, @Entity, @EntityId, @Diff, @OccurredAt)
            """;
        AddParameter(command, "@Id", id);
        AddParameter(command, "@TenantId", tenantId);
        AddParameter(command, "@ActorId", DBNull.Value);
        AddParameter(command, "@Action", action);
        AddParameter(command, "@Entity", "Login");
        AddParameter(command, "@EntityId", DBNull.Value);
        AddParameter(command, "@Diff", DBNull.Value);
        AddParameter(command, "@OccurredAt", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        command.ExecuteNonQuery();
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
