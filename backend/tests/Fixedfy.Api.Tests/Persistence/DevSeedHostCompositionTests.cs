using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fixedfy.Api.Tests.Persistence;

/// <summary>
/// Tarea 4.5 (rojo) — observabilidad del gate en el host REAL (delta <c>data-platform</c> "Sin
/// credenciales de producción en seed"): en Production el servicio de seed ni siquiera está
/// registrado (no hay "paso" que intentar); en Development se registra y su paso controlado queda
/// ejecutado al arrancar el host. P1: el paso no escribe en BD (no hay tablas); es el marco con
/// punto de extensión hacia spec 003, no un falso seed persistente.
/// </summary>
public sealed class DevSeedHostCompositionTests
{
    [Fact]
    public void Seed_ProductionEnvironment_DoesNotRun()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.ProductionEnvironment);

        var seeds = factory.Services
            .GetServices<IHostedService>()
            .OfType<DevSeedHostedService>()
            .ToList();

        // Registro ausente ⇒ en Production no se ofrece ni se ejecuta el paso de seed jamás.
        Assert.Empty(seeds);
    }

    [Fact]
    public void Seed_ProductionStagingEnvironment_DoesNotRun()
    {
        using var factory = new FixedfyApiFactory(environment: "Staging");

        Assert.Empty(factory.Services
            .GetServices<IHostedService>()
            .OfType<DevSeedHostedService>());
    }

    [Fact]
    public async Task Seed_DevelopmentEnvironment_RunnerOfferedAndStepExecuted()
    {
        using var factory = new FixedfyApiFactory();

        // Emitir una petición arranca el host (IHostedService.StartAsync) sobre el PipelineStarted de TestServer.
        using var probe = await factory.CreateClient().GetAsync("/");

        var seeds = factory.Services
            .GetServices<IHostedService>()
            .OfType<DevSeedHostedService>()
            .ToList();

        var seed = Assert.Single(seeds);
        Assert.True(seed.Runner.SeedStepExecuted);
    }
}
