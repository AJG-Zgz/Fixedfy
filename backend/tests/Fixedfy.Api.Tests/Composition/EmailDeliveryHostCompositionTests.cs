using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Infrastructure.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Fixedfy.Api.Tests.Composition;

/// <summary>
/// Composición del job de entrega de notificaciones por EMAIL (spec 009, T3): el adaptador
/// <c>IHostedService</c> (bucle <c>PeriodicTimer</c> ~30 s) está REGISTRADO en todos los entornos
/// de host (patrón del job de retención, H-10: registro SIEMPRE, el NoOp lo decide el runner por
/// configuración) y el runner singleton es resolvable. SIN ejecutar el bucle: el gate de
/// política (SMTP sin configurar → tick Skipped, fail-closed) lo verifica T2 en los tests del
/// runner; aquí solo importa el cableado del host.
/// </summary>
public sealed class EmailDeliveryHostCompositionTests
{
    [Fact]
    public void Host_HasEmailDeliveryHostedServiceRegisteredInAnyEnvironment()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();

        var hostedServices = factory.Services.GetServices<IHostedService>();

        Assert.Contains(hostedServices, service => service is EmailNotificationDeliveryHostedService);
    }

    [Fact]
    public void Runner_IsResolvableSingletonFromHostServices()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();

        // El singleton vive en Infrastructure (T2); el adaptador lo resuelve del contenedor. La
        // resolución no abre BD: solo construye el grafo del runner (options + sender + renderer).
        var runner = factory.Services.GetRequiredService<EmailNotificationDeliveryRunner>();

        Assert.NotNull(runner);
    }
}
