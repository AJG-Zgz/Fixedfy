using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>Organización estable del seed de desarrollo (spec 002: aún sin tabla Organization).</summary>
    public static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
}

/// <summary>
/// Gate del seed: la autoridad es el nombre de entorno autoritativo del host
/// (<c>builder.Environment.EnvironmentName</c> en Api — misma fuente del gate Sqlite de 3.4/3.5).
/// BE-02/03/04 (auditoría 10.2): la semántica es exactamente la allowlist compartida
/// <see cref="Environments.SandboxEnvironments.IsSandbox"/> — un único predicado de sandbox para
/// todos los gates por entorno; Staging/Production/desconocido quedan fuera (fail-closed).
/// </summary>
public static class DevSeedGate
{
    /// <summary><see langword="true"/> únicamente para Development/Test (trim, case-insensitive).</summary>
    public static bool IsSeedEnvironment(string? environmentName)
        => Environments.SandboxEnvironments.IsSandbox(environmentName);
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
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly bool _writeToDatabase;

    /// <summary>Crea el runner con el entorno autoritativo del host y su logger.</summary>
    public DevSeedRunner(string? environmentName, ILogger<DevSeedRunner> logger)
        : this(environmentName, logger, scopeFactory: null, writeToDatabase: false)
    {
    }

    /// <summary>
    /// Crea el runner con escritura opcional en BD (spec 002). En hosts de prueba con base de
    /// datos inalcanzable se desactiva (<c>Database:Seed=false</c>) para no penalizar el arranque;
    /// el gate de entorno se evalúa SIEMPRE.
    /// </summary>
    public DevSeedRunner(
        string? environmentName,
        ILogger<DevSeedRunner> logger,
        IServiceScopeFactory? scopeFactory,
        bool writeToDatabase)
    {
        _environmentName = environmentName;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scopeFactory = scopeFactory;
        _writeToDatabase = writeToDatabase;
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
    /// Materializa el usuario de desarrollo (<c>admin@fixedfy.test</c>, tenant estable) de forma
    /// idempotente cuando la escritura está habilitada. Cualquier fallo de BD se registra sin PII
    /// y no tumba el arranque (dev puede levantar antes que la migración).
    /// </summary>
    private void ExecuteStep()
    {
        SeedStepExecuted = true;

        // Sin PII real ni secretos: dominio .test ficticio y sin contraseña en el log (AGENTS §8).
        _logger.LogInformation(
            "Seed de desarrollo reconocido: tenant={TenantSlug}, admin={AdminEmail}, write={Write}.",
            DevSeedData.TenantSlug,
            DevSeedData.AdminEmail,
            _writeToDatabase);

        if (!_writeToDatabase || _scopeFactory is null)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var passwordHasher = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var existing = dbContext.Users.FirstOrDefault(user => (string)user.Email == DevSeedData.AdminEmail);
            if (existing is not null)
            {
                return;
            }

            var email = Fixedfy.Domain.Identity.ValueObjects.Email.Create(DevSeedData.AdminEmail).Value;
            var passwordHash = Fixedfy.Domain.Identity.ValueObjects.PasswordHash.CreateFromHash(
                passwordHasher.Hash(DevSeedData.AdminPasswordDevelopmentOnly));

            var created = Fixedfy.Domain.Identity.User.Create(email, passwordHash, DevSeedData.TenantId, clock);
            if (created.IsFailure)
            {
                _logger.LogWarning("Seed de desarrollo: usuario no creado ({Code}).", created.Error.Code);
                return;
            }

            dbContext.Users.Add(created.Value);
            dbContext.SaveChanges();
            _logger.LogInformation("Seed de desarrollo aplicado: usuario admin creado.");
        }
        catch (Exception exception)
        {
            // Sin detalles de conexión ni credenciales: tipo y mensaje acotado.
            _logger.LogWarning(
                "Seed de desarrollo no aplicado (BD no disponible: {ExceptionType}).",
                exception.GetType().Name);
        }
    }
}
