namespace Fixedfy.Infrastructure;

/// <summary>
/// Valores admitidos para <c>Database:Provider</c> (variable <c>Database__Provider</c>).
/// </summary>
public static class DatabaseProviders
{
    public const string Postgres = "Postgres";
    public const string SqlServer = "SqlServer";

    internal const string PostgresKey = "postgres";
    internal const string SqlServerKey = "sqlserver";
}

/// <summary>
/// Valores admitidos para <c>Storage:Provider</c> (variable <c>Storage__Provider</c>).
/// </summary>
public static class StorageProviders
{
    public const string Local = "Local";

    internal const string LocalKey = "local";
}
