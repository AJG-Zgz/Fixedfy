using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Host de pruebas de la API. Solo existe en el proyecto de tests: el endpoint
/// artificial de fallo (<see cref="TestFaultMiddleware"/>) NO se registra en el producto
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

    private readonly IReadOnlyDictionary<string, string?> _overrides;
    private readonly string _environment;
    private readonly bool _enableTestFaultEndpoint;

    public FixedfyApiFactory(
        IReadOnlyDictionary<string, string?>? settings = null,
        string environment = DevelopmentEnvironment,
        bool enableTestFaultEndpoint = false)
    {
        _overrides = settings ?? new Dictionary<string, string?>();
        _environment = environment;
        _enableTestFaultEndpoint = enableTestFaultEndpoint;

        StorageRoot = Path.Combine(Path.GetTempPath(), "fixedfy-api-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(StorageRoot);
    }

    /// <summary>Directorio temporal de almacenamiento: evita escribir dentro del repositorio.</summary>
    public string StorageRoot { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);

        // Valores por defecto del host de pruebas; los overrides del test se añaden después
        // para que ganen (las fuentes de configuración se resuelven en orden inverso).
        builder.ConfigureAppConfiguration((_, configurationBuilder) =>
            configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "Local",
                ["Storage:Local:Path"] = StorageRoot,
                ["Serilog:MinimumLevel:Default"] = "Error",
                ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Error",
            }));

        if (_overrides.Count > 0)
        {
            builder.ConfigureAppConfiguration((_, configurationBuilder) =>
                configurationBuilder.AddInMemoryCollection(_overrides));
        }

        if (_enableTestFaultEndpoint)
        {
            // Añadido al pipeline después de los middleware de la aplicación y antes del
            // middleware de endpoints: así el exception handler de ProblemDetails lo envuelve
            // y la respuesta es RFC 7807 real de extremo a extremo.
            builder.Configure(app => app.UseMiddleware<TestFaultMiddleware>());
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
