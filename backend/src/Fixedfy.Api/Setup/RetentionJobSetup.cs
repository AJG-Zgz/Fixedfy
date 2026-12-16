using Fixedfy.Infrastructure.Identity;
using Microsoft.Extensions.Hosting;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Adaptador <c>IHostedService</c> del job de retención de usuarios desactivados (spec 004, US-8/
/// D4/H-10): Infrastructure aporta el runner PURO SIN referencia a Hosting.Abstractions (mismo
/// patrón que el seed, <see cref="DevSeedHostedService"/>); Api, dueña del ciclo de vida del host,
/// lo expone como servicio de fondo. El runner ya es singleton (composición de Infrastructure).
/// </summary>
/// <remarks>
/// <para>
/// <b>Registro SIEMPRE</b> (H-10): el hosted service se ofrece en TODOS los entornos; el NoOp lo
/// decide la configuración (<c>Retention:DeactivatedUsers:Enabled=false</c> ⇒ tick observables solo
/// con log, sin leer candidatos ni auditar, H-14) — el gate es de POLÍTICA, no de registro, a
/// diferencia del seed (que es de entorno y solo en sandbox).
/// </para>
/// <para>
/// El bucle vive en una tarea de fondo con <see cref="PeriodicTimer"/> de ~6 h (primer tick tras el
/// primer intervalo: un reinicio del host no fuerza barrido). Los errores del tick NO rompen el
/// host (H-10, reintento en el siguiente ciclo); la cancelación ordenada del host propaga
/// <see cref="OperationCanceledException"/> y se consume en <see cref="StopAsync"/>.
/// </para>
/// </remarks>
internal sealed class RetentionAnonymizationHostedService : IHostedService
{
    private readonly RetentionAnonymizationJobRunner _runner;
    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    public RetentionAnonymizationHostedService(RetentionAnonymizationJobRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    /// <summary>Runner observable para tests de composición (patrón <see cref="DevSeedHostedService"/>).</summary>
    public RetentionAnonymizationJobRunner Runner => _runner;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => _runner.RunAsync(_cancellation.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_loop is null)
        {
            return;
        }

        _cancellation!.Cancel();

        try
        {
            // El bucle termina con OperationCanceledException al cancelar el PeriodicTimer: es la
            // cancelación ORDENADA del host, no un fallo del job (contrato de RunAsync).
            await _loop;
        }
        catch (OperationCanceledException)
        {
            // Esperado: el host se está deteniendo.
        }
    }
}

/// <summary>
/// Composición del job de retención en el host: registra el adaptador <c>IHostedService</c> en
/// TODOS los entornos (H-10); el NoOp por configuración lo resuelve el runner en cada tick.
/// </summary>
public static class RetentionJobSetup
{
    public static IServiceCollection AddFixedfyRetentionJob(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // El runner es singleton (Infrastructure); el adaptador lo resuelve del contenedor.
        services.AddHostedService<RetentionAnonymizationHostedService>();

        return services;
    }
}
