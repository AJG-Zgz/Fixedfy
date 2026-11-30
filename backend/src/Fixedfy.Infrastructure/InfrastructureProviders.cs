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

/// <summary>
/// Claves de configuración del gate de cuotas (delta <c>quota-guard</c>, AGENTS.md §6). Defecto
/// seguro: sin <c>Billing:Enabled</c> la plataforma opera con <c>NoOpQuotaGuard</c> y sin tablas.
/// </summary>
public static class BillingConfiguration
{
    /// <summary>Sección raíz (<c>Billing</c>).</summary>
    public const string SectionName = "Billing";

    /// <summary><c>Billing:Enabled</c> (bool, defecto <see langword="false"/>).</summary>
    public const string EnabledKey = "Billing:Enabled";

    /// <summary><c>Billing:Provider</c>: obligatorio solo cuando <see cref="EnabledKey"/> es true.</summary>
    public const string ProviderKey = "Billing:Provider";
}

/// <summary>
/// Valores admitidos para <c>Billing:Provider</c>. OCP (AGENTS.md §2): proveedor nuevo = clase
/// nueva + clave admitida en la fábrica de composición; ningún consumidor ramifica por nombre.
/// </summary>
public static class BillingProviders
{
    /// <summary>Doble de desarrollo/pruebas: límites por config, contadores en memoria (P1).</summary>
    public const string Mock = "Mock";

    internal const string MockKey = "mock";
}
