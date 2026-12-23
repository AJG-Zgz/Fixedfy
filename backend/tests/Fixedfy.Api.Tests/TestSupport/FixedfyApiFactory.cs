using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Host de pruebas de la API. Solo existe en el proyecto de tests: el seam de fallo
/// (<see cref="TestFaultPaths"/>) se activa vía configuración (<c>Testing:FaultEndpoint=true</c>)
/// y el producto no lo expone salvo en entornos no-productivos con esa bandera explícita
/// (spec 001 plan §4: "No incluir endpoint artificial de error/validación en el producto").
/// </summary>
public sealed class FixedfyApiFactory : WebApplicationFactory<Program>, IDisposable
{
    public const string DevelopmentEnvironment = "Development";
    public const string ProductionEnvironment = "Production";

    /// <summary>
    /// Cadena de conexión deliberadamente inalcanzable (puerto cerrado en localhost):
    /// hace que el check de base de datos degrade de forma inmediata y determinista,
    /// sin depender de Docker.
    /// </summary>
    public const string UnreachableDatabaseConnectionString =
        "Host=127.0.0.1;Port=1;Database=fixedfy-test;Username=fixedfy;Password=not-a-real-secret;Timeout=1";

    /// <summary>
    /// Clave maestra de protección de secretos 2FA (spec 004) SOLO PARA HOSTS DE PRUEBAS: con
    /// <c>ValidateOnStart</c> (fail-fast de H-02) todo host de test necesita una clave válida,
    /// también los Production. En SANDBOX los hosts usan la MISMA clave SOLO-DEV de
    /// appsettings.Development.json; en hosts no-sandbox la factoría usa una clave DISTINTA
    /// (BE-A-03: la clave del repo está en deny-list fuera de sandbox, con lo cual un host
    /// Production de pruebas no podría arrancar con ella). NUNCA usar en despliegues reales.
    /// </summary>
    public const string DevelopmentEncryptionKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    /// <summary>
    /// Clave de prueba para hosts NO-sandbox (BE-A-03): determinista (bytes 0x40..0x5F, 32 bytes
    /// base64) y deliberadamente DISTINTA de <see cref="DevelopmentEncryptionKey"/>, que está en
    /// deny-list fuera de sandbox. NUNCA usar en despliegues reales.
    /// </summary>
    public static readonly string NonSandboxTestEncryptionKey =
        Convert.ToBase64String(Enumerable.Range(0, 32).Select(offset => (byte)(0x40 + offset)).ToArray());

    private readonly IReadOnlyDictionary<string, string?> _overrides;
    private readonly string _environment;
    private readonly bool _enableTestFaultEndpoint;
    private readonly bool _enableTestAuthentication;
    private readonly Action<IServiceCollection>? _configureTestServices;

    public FixedfyApiFactory(
        IReadOnlyDictionary<string, string?>? settings = null,
        string environment = DevelopmentEnvironment,
        bool enableTestFaultEndpoint = false,
        bool enableTestAuthentication = false,
        Action<IServiceCollection>? configureTestServices = null)
    {
        _overrides = settings ?? new Dictionary<string, string?>();
        _environment = environment;
        _enableTestFaultEndpoint = enableTestFaultEndpoint;
        _enableTestAuthentication = enableTestAuthentication;
        _configureTestServices = configureTestServices;

        StorageRoot = Path.Combine(Path.GetTempPath(), "fixedfy-api-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(StorageRoot);
    }

    /// <summary>Directorio temporal de almacenamiento: evita escribir dentro del repositorio.</summary>
    public string StorageRoot { get; }

    /// <summary>
    /// PEM de prueba para hosts Production: la tarea 8.4 (CO-009) exige resolver la clave en el
    /// arranque fuera de sandbox, así que un host Production sin PEM ya no arranca. Los tests
    /// Production existentes reciben esta clave; el test de CO-009 la anula con null y verifica
    /// el fallo de arranque.
    /// </summary>
    private static readonly string ProductionTestSigningKeyPem = CreateTestSigningKeyPem();

    private static string CreateTestSigningKeyPem()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);

        // Esquema de autenticación de pruebas (tarea 3.5): se registra SOLO cuando el test lo pide,
        // para no alterar los tests existentes. Vía IStartupFilter (ConfigureTestServices), no
        // builder.Configure(...): verificado empíricamente que inyectar middleware con Configure
        // desde el factory en una app de hosting mínimo (WebApplication) reemplaza la tubería y
        // desmapea los endpoints del producto (todo → 404). El filtro envuelve la tubería real sin
        // sustituirla: monta HttpContext.User desde cabeceras de prueba y delega; el producto
        // permanece agnóstico y solo lee claims (en 002 los pondrá el JWT verificado).
        if (_enableTestAuthentication)
        {
            builder.ConfigureTestServices(services =>
                services.AddTransient<IStartupFilter, TestAuthenticationStartupFilter>());
        }

        // Gancho genérico de servicios de prueba (tarea 5.1): registro AÑADIDO al contenedor del
        // host real (no lo reemplaza), p. ej. el ILogEventSink de memoria que la composición de
        // Serilog recoge para verificar anti-PII sobre la tubería de producción.
        if (_configureTestServices is not null)
        {
            builder.ConfigureTestServices(_configureTestServices);
        }

        // Valores por defecto del host de pruebas; los overrides del test se añaden después
        // para que ganen (las fuentes de configuración se resuelven en orden inverso).
        // La BD siempre se aponta a una cadena inalcanzable: los checks degradan rápido y
        // sin Docker; los tests que necesitan Postgres real ponen su propia variable (Requires=docker).
        var defaults = new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Local",
            ["Storage:Local:Path"] = StorageRoot,
            ["Database:Provider"] = "Postgres",
            ["ConnectionStrings:Database"] = UnreachableDatabaseConnectionString,
            ["Database:Seed"] = "false",
            // Spec 009 (T3): canal SMTP de notificaciones DESHABILITADO en todos los hosts de
            // prueba (appsettings.Development.json lo activa para el dev real contra MailHog;
            // en tests no hay servidor SMTP): el tick del job de entrega es Skipped —
            // fail-closed, sin envíos de fondo ni reintentos quemados en las suites.
            ["Smtp:Host"] = "",
            // Spec 004: clave SOLO de prueba para el fail-fast ValidateOnStart (H-02). BE-A-03:
            // en sandbox la del repo (deny-list solo fuera de sandbox); fuera de sandbox una
            // clave de prueba DISTINTA (el host Production de pruebas no podría arrancar con la
            // del repo).
            ["Identity:TwoFactor:EncryptionKey"] = Fixedfy.Infrastructure.Environments.SandboxEnvironments.IsSandbox(_environment)
                ? DevelopmentEncryptionKey
                : NonSandboxTestEncryptionKey,
            ["Serilog:MinimumLevel:Default"] = "Error",
            ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Error",
        };

        if (_enableTestFaultEndpoint)
        {
            defaults["Testing:FaultEndpoint"] = "true";
        }

        // CO-009 (tarea 8.4): fuera de sandbox (Production/Staging/desconocido) el arranque exige
        // clave; los hosts no-sandbox de pruebas obtienen un PEM efímero por defecto (un test
        // puede anularlo con null).
        if (!Fixedfy.Infrastructure.Environments.SandboxEnvironments.IsSandbox(_environment))
        {
            defaults["Jwt:SigningKeyPem"] = ProductionTestSigningKeyPem;
        }

        builder.ConfigureAppConfiguration((_, configurationBuilder) =>
            configurationBuilder.AddInMemoryCollection(defaults));

        if (_overrides.Count > 0)
        {
            builder.ConfigureAppConfiguration((_, configurationBuilder) =>
                configurationBuilder.AddInMemoryCollection(_overrides));
        }

        base.ConfigureWebHost(builder);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                if (Directory.Exists(StorageRoot))
                {
                    Directory.Delete(StorageRoot, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best effort: el SO limpia el directorio temporal.
            }
        }

        base.Dispose(disposing);
    }
}
