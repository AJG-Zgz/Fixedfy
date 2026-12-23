using Fixedfy.Infrastructure.Notifications;
using Microsoft.Extensions.Hosting;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Adaptador <c>IHostedService</c> del job de entrega de notificaciones por EMAIL (spec 009,
/// US-3; tarea T3): Infrastructure aporta el runner PURO SIN referencia a Hosting.Abstractions
/// (<see cref="EmailNotificationDeliveryRunner"/>, con tick unitario
/// <see cref="EmailNotificationDeliveryRunner.ExecuteOnceAsync"/>) y Api, dueña del ciclo de
/// vida del host, monta aquí el bucle <see cref="PeriodicTimer"/> (~30 s) — MISMO patrón que el
/// job de retención (<c>RetentionAnonymizationHostedService</c>/<c>DevSeedHostedService</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Registro SIEMPRE</b> (patrón del job de retención, H-10): el hosted service se ofrece en
/// TODOS los entornos; el gate de POLÍTICA vive dentro del runner — sin SMTP configurado el tick
/// es NoOp observable (<c>EmailDeliveryTickOutcome.SkippedOutcome</c>, fail-closed: la cola NO
/// se consume y NO se queman reintentos), de modo que el job jamás tumba el host ni altera el
/// comportamiento del producto sin el canal configurado.
/// </para>
/// <para>
/// El bucle vive en una tarea de fondo con <see cref="PeriodicTimer"/> de ~30 s (primer tick tras
/// el primer intervalo: el arranque del host no fuerza una pasada inmediata). Los errores del
/// tick NO rompen el host (el runner los registra y dejan las filas Pending para el siguiente
/// ciclo); la cancelación ordenada del host propaga <see cref="OperationCanceledException"/> y se
/// consume en <see cref="StopAsync"/> (gracia del shutdown: se espera a que el tick en curso
/// termine).
/// </para>
/// </remarks>
internal sealed class EmailNotificationDeliveryHostedService : IHostedService
{
    /// <summary>Período del bucle (spec 009/plan §8: ~30 s; el backoff de reintentos de las filas
    /// Failed lo da este período — un fallo se reintenta en el siguiente tick).</summary>
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(30);

    private readonly EmailNotificationDeliveryRunner _runner;
    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    public EmailNotificationDeliveryHostedService(EmailNotificationDeliveryRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    /// <summary>Runner observable para tests de composición (patrón <see cref="DevSeedHostedService"/>).</summary>
    public EmailNotificationDeliveryRunner Runner => _runner;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => RunLoopAsync(_cancellation.Token));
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
            // cancelación ORDENADA del host, no un fallo del job.
            await _loop;
        }
        catch (OperationCanceledException)
        {
            // Esperado: el host se está deteniendo.
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(Period);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                // El tick SIEMPRE devuelve (el runner captura los errores de la pasada y los
                // registra): el fallo de una fila/lote jamás rompe el bucle ni el host.
                await _runner.ExecuteOnceAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelación ordenada del host (StopAsync o lifetime): fin del bucle.
        }
    }
}

/// <summary>
/// Composición del job de entrega de email en el host (spec 009, T3): registra el adaptador
/// <c>IHostedService</c> en TODOS los entornos; el NoOp por configuración (SMTP ausente) lo
/// decide el runner en cada tick (fail-closed, sin consumo de cola).
/// </summary>
public static class EmailDeliveryJobSetup
{
    public static IServiceCollection AddFixedfyEmailDeliveryJob(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // El runner es singleton (Infrastructure); el adaptador lo resuelve del contenedor.
        services.AddHostedService<EmailNotificationDeliveryHostedService>();

        return services;
    }
}
