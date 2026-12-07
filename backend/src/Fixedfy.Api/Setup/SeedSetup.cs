using Fixedfy.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Adaptador <c>IHostedService</c> del seed (tarea 4.5): Infrastructure aporta el runner SIN
/// referencia de hosting (evita un paquete nuevo); Api, dueña del ciclo de vida del host, lo
/// expone al arranque. <see cref="Runner"/> queda observable para los tests de composición.
/// </summary>
internal sealed class DevSeedHostedService(DevSeedRunner runner) : IHostedService
{
    /// <summary>Runner controlado por el gate de entorno.</summary>
    public DevSeedRunner Runner { get; } = runner ?? throw new ArgumentNullException(nameof(runner));

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Runner.Run();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Composición del seed de desarrollo (tarea 4.5; AGENTS §8; delta <c>data-platform</c> "Sin
/// credenciales de producción en seed"). El gate recibe
/// <c>builder.Environment.EnvironmentName</c>, la fuente autoritativa del entorno (misma que el
/// gate Sqlite de 3.4/3.5), nunca un valor del cliente.
/// </summary>
public static class SeedSetup
{
    /// <summary>
    /// Registra el hosted service de seed SOLO en Development/Test. En
    /// Production/Staging/desconocido no queda NINGÚN <c>IHostedService</c> de seed (observable en
    /// <c>GetServices&lt;IHostedService&gt;()</c>) y el runner re-evalúa el gate al arrancar.
    /// P1: el paso no escribe en BD (sin tablas); es el marco con punto de extensión hacia 003.
    /// </summary>
    public static IServiceCollection AddFixedfyDevSeed(
        this IServiceCollection services,
        string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (DevSeedGate.IsSeedEnvironment(environmentName))
        {
            services.AddHostedService(sp => new DevSeedHostedService(
                new DevSeedRunner(
                    environmentName,
                    sp.GetRequiredService<ILogger<DevSeedRunner>>(),
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    writeToDatabase: ShouldSeedDatabase(sp))));
        }

        return services;
    }

    /// <summary>
    /// Lectura diferida de <c>Database:Seed</c>: por defecto escribe (dev real); los hosts con BD
    /// inalcanzable lo desactivan explícitamente (<c>Database:Seed=false</c>).
    /// </summary>
    private static bool ShouldSeedDatabase(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        return !string.Equals(
            configuration["Database:Seed"]?.Trim(),
            "false",
            StringComparison.OrdinalIgnoreCase);
    }
}
