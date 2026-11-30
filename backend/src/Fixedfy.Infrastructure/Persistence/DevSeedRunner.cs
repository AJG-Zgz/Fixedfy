using Microsoft.Extensions.Logging;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Identificadores exactos del seed de desarrollo (AGENTS.md §8; delta <c>data-platform</c>
/// "Sin credenciales de producción en seed"). El dominio <c>.test</c> garantiza que ninguna
/// dirección puede ser una cuenta real y <c>Admin123!</c> es la contraseña PÚBLICAMENTE documentada
/// para entornos locales: no es un secreto y está prohibida fuera de Development/Test.
/// </summary>
public static class DevSeedData
{
    /// <summary>Slug de la organización de pruebas.</summary>
    public const string TenantSlug = "test-tenant";

    /// <summary>Cuenta de administración de pruebas (ficticia, dominio .test).</summary>
    public const string AdminEmail = "admin@fixedfy.test";

    /// <summary>Contraseña de desarrollo documentada en AGENTS.md §8. SOLO Development/Test.</summary>
    public const string AdminPasswordDevelopmentOnly = "Admin123!";
}

/// <summary>
/// Gate del seed: la autoridad es el nombre de entorno autoritativo del host
/// (<c>builder.Environment.EnvironmentName</c> en Api — misma fuente del gate Sqlite de 3.4/3.5).
/// Solo Development y Test; Staging, Production y cualquier valor desconocido quedan fuera
/// (falla cerrado: entorno raro ≠ seed).
/// </summary>
public static class DevSeedGate
{
    /// <summary><see langword="true"/> únicamente para Development/Test (trim, case-insensitive).</summary>
    public static bool IsSeedEnvironment(string? environmentName)
    {
        var name = environmentName?.Trim();
        return string.Equals(name, "Development", StringComparison.OrdinalIgnoreCase)
               || string.Equals(name, "Test", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Runner del paso de seed de desarrollo (tarea 4.5). EN SPEC 001 NO ESCRIBE EN BD: la decisión P1
/// no tiene tablas donde materializar; el paso ejecutado es el MARCO controlado y verificable —
/// la materialización real de <see cref="DevSeedData"/> (organización/usuarios/roles) es el punto
/// de extensión de spec 003. El alojamiento como <c>IHostedService</c> vive en Api (adaptador
/// <c>DevSeedHostedService</c>): Infrastructure no referencia Hosting.Abstractions y no debe
/// hacerlo (evita una dependencia nueva, regla de la fase).
/// </summary>
/// <remarks>
/// Doble defensa: la composición solo ofrece el adaptador en Development/Test (gate en Api) y el
/// propio <see cref="Run"/> re-evalúa el gate: aun instanciado a la fuerza con Production, el paso
/// no ejecuta. Nunca se loguea la contraseña (AGENTS §8/§10).
/// </remarks>
public sealed class DevSeedRunner
{
    private readonly string? _environmentName;
    private readonly ILogger<DevSeedRunner> _logger;

    /// <summary>Crea el runner con el entorno autoritativo del host y su logger.</summary>
    public DevSeedRunner(string? environmentName, ILogger<DevSeedRunner> logger)
    {
        _environmentName = environmentName;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// <see langword="true"/> si el paso controlado ejecutó (observable para los tests del gate).
    /// </summary>
    public bool SeedStepExecuted { get; private set; }

    /// <summary>Ejecuta el paso del seed solo si el entorno lo autoriza.</summary>
    public void Run()
    {
        if (!DevSeedGate.IsSeedEnvironment(_environmentName))
        {
            // Defensivo: no debe llegar nunca (el registro ya filtra por el mismo gate).
            _logger.LogWarning("Paso de seed invocado fuera de Development/Test; ignorado.");
            return;
        }

        ExecuteStep();
    }

    /// <summary>
    /// Punto de extensión hacia spec 003: reemplazar por la escritura idempotente de la
    /// organización <c>test-tenant</c> y el usuario <c>admin@fixedfy.test</c> a través del
    /// <c>FixedfyDbContext</c> (jamás <c>EnsureCreated</c>; la primera migración llega con el
    /// primer agregado persistente). En 001 solo deja constancia del paso planificado.
    /// </summary>
    private void ExecuteStep()
    {
        SeedStepExecuted = true;

        // Sin PII real ni secretos: dominio .test ficticio y sin contraseña en el log (AGENTS §8).
        _logger.LogInformation(
            "Seed de desarrollo reconocido (P1: sin tablas; materialización con spec 003): tenant={TenantSlug}, admin={AdminEmail}.",
            DevSeedData.TenantSlug,
            DevSeedData.AdminEmail);
    }
}
