namespace Fixedfy.Infrastructure;

/// <summary>
/// Valores admitidos para <c>Database:Provider</c> (variable <c>Database__Provider</c>).
/// </summary>
public static class DatabaseProviders
{
    public const string Postgres = "Postgres";
    public const string SqlServer = "SqlServer";

    /// <summary>
    /// Solo Development/Test (delta <c>data-platform</c>): el selector de composición lo rechaza
    /// con entorno Production. Design-time (<c>dotnet ef</c>) lo admite: es una herramienta de dev.
    /// </summary>
    public const string Sqlite = "Sqlite";

    internal const string PostgresKey = "postgres";
    internal const string SqlServerKey = "sqlserver";
    internal const string SqliteKey = "sqlite";
}

/// <summary>
/// Valores admitidos para <c>Storage:Provider</c> (variable <c>Storage__Provider</c>).
/// </summary>
public static class StorageProviders
{
    public const string Local = "Local";

    internal const string LocalKey = "local";
}
