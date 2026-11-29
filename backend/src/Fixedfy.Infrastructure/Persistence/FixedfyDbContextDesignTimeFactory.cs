using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Factoría design-time para <c>dotnet ef</c> (tarea 3.4). Lee <c>Database__Provider</c> y
/// <c>ConnectionStrings__Database</c> del entorno con defectos seguros: cadenas locales sin
/// credenciales que comandos como <c>migrations list</c> ni siquiera usan porque no conectan.
/// NO sustituye la composición de runtime (<c>AddFixedfyDatabase</c>, config diferida).
/// </summary>
/// <remarks>
/// Spec 001 decisión P1: en esta fase no existen migraciones; <c>dotnet ef migrations list</c>
/// debe responder vacío de forma controlada. <c>migrations add</c> y <c>database update</c>
/// permanecen prohibidos hasta el change que introduzca tablas de negocio, con backup/rollback
/// definidos (AGENTS.md §8).
/// </remarks>
public sealed class FixedfyDbContextDesignTimeFactory : IDesignTimeDbContextFactory<FixedfyDbContext>
{
    /// <inheritdoc />
    public FixedfyDbContext CreateDbContext(string[] args)
    {
        var provider = ReadEnvironment("Database__Provider") ?? DatabaseProviders.PostgresKey;
        var connectionString = ReadEnvironment("ConnectionStrings__Database")
            ?? DesignOnlyConnectionString(provider);

        var optionsBuilder = new DbContextOptionsBuilder<FixedfyDbContext>();
        switch (Normalize(provider))
        {
            case DatabaseProviders.PostgresKey:
                optionsBuilder.UseNpgsql(connectionString);
                break;
            case DatabaseProviders.SqlServerKey:
                optionsBuilder.UseSqlServer(connectionString);
                break;
            case DatabaseProviders.SqliteKey:
                // Design-time es una herramienta de desarrollo: Sqlite no está gateado aquí
                // (el gate de Production vive en la composición de runtime, delta data-platform).
                optionsBuilder.UseSqlite(connectionString);
                break;
            default:
                throw new InvalidOperationException(
                    $"Proveedor de base de datos no soportado en design-time: '{provider}'.");
        }

        // Design-time no hay petición autenticada: NullTenantContext ⇒ el modelo se construye con
        // la convención aplicada (filtro sin-match), idéntico al runtime sin contexto resuelto.
        return new FixedfyDbContext(optionsBuilder.Options, NullTenantContext.Instance);
    }

    private static string? ReadEnvironment(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();

    // Locales, SIN credenciales y con puerto muerto deliberado (Puerto 1: ningún servicio
    // legítimo escucha allí) para que ni siquiera un comando que intente leer metadatos de la
    // base de datos toque un servidor real. El runtime y los hosts de prueba SIEMPRE aportan su
    // propia ConnectionStrings__Database; esto es solo el defecto para design-time.
    // Sqlite escribe su fichero de diseño en temp (jamás dentro del repositorio).
    private static string DesignOnlyConnectionString(string provider) => Normalize(provider) switch
    {
        DatabaseProviders.PostgresKey => "Host=localhost;Port=1;Database=fixedfy_design",
        DatabaseProviders.SqlServerKey =>
            "Server=localhost,1;Database=fixedfy_design;Integrated Security=True;TrustServerCertificate=True",
        DatabaseProviders.SqliteKey =>
            $"Data Source={Path.Combine(Path.GetTempPath(), "fixedfy_design.db")}",
        _ => throw new InvalidOperationException(
            $"Proveedor de base de datos no soportado en design-time: '{provider}'."),
    };
}
