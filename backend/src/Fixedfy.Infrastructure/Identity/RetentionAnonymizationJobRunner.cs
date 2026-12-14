using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Common;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Resultado de un tick del job de retención, para tests y logs del host (sin datos de
/// identidad: H-14 — solo conteos/estado del job).
/// </summary>
/// <param name="Executed"><see langword="true"/> si se envió el comando de Application.</param>
/// <param name="Disabled">NoOp por configuración (<c>Enabled=false</c>, H-14: solo log).</param>
/// <param name="Failed">El tick falló y se registró el error (el siguiente ciclo reintenta).</param>
/// <param name="Examined">Candidatos examinados por el handler (0 en NoOp/fallo).</param>
/// <param name="Anonymized">Usuarios anonimizados en el tick (0 en NoOp/fallo).</param>
/// <param name="Skipped">Candidatos descartados por re-validación S-03 (0 en NoOp/fallo).</param>
public sealed record RetentionTickOutcome(
    bool Executed,
    bool Disabled,
    bool Failed,
    int Examined,
    int Anonymized,
    int Skipped)
{
    /// <summary>Tick NoOp observable (configuración deshabilitada, H-14).</summary>
    public static readonly RetentionTickOutcome DisabledOutcome = new(false, true, false, 0, 0, 0);

    /// <summary>Tick fallido (error registrado; el host NO se rompe).</summary>
    public static readonly RetentionTickOutcome FailedOutcome = new(false, false, true, 0, 0, 0);
}

/// <summary>
/// Runner PURO del job de retención de usuarios desactivados (spec 004, US-8/D4/H-10): un
/// <see cref="PeriodicTimer"/> de ~6 h que envía <see cref="RetentionAnonymizationTickCommand"/>
/// vía MediatR. Infraestructura SIN referencia a Hosting.Abstractions (mismo patrón que
/// <c>DevSeedRunner</c>): el adaptador <c>IHostedService</c> y su wiring en el host son de
/// BE-04 — aquí solo existe el bucle invocable (<see cref="RunAsync"/>) y el tick unitario
/// (<see cref="ExecuteTickAsync"/>), testables en caliente.
/// </summary>
/// <remarks>
/// <para>
/// <b>Errores no rompen el host</b> (H-10): cualquier excepción del tick se registra y el
/// siguiente ciclo reintenta (el caso de uso es idempotente: usuarios ya anonimizados se
/// descartan). Con <c>Retention:DeactivatedUsers:Enabled=false</c> el tick es NoOp observable
/// (H-14: solo log del job, sin leer candidatos ni auditar).
/// </para>
/// <para>
/// El comando se envía en un SCOPE nuevo por tick (el job no vive dentro de una petición HTTP;
/// los servicios scoped —DbContext, repos— se resuelven por tick y se liberan al terminar).
/// </para>
/// </remarks>
public sealed class RetentionAnonymizationJobRunner(
    IServiceScopeFactory scopeFactory,
    IOptions<RetentionOptions> options,
    ILogger<RetentionAnonymizationJobRunner> logger)
{
    /// <summary>Período del job (plan §2/D4: PeriodicTimer de ~6 horas).</summary>
    public static readonly TimeSpan DefaultPeriod = TimeSpan.FromHours(6);

    /// <summary>
    /// Ejecuta UN tick ahora (lo usa el bucle y los tests): NoOp si la retención está
    /// deshabilitada; en caso contrario envía el comando y devuelve el resultado observado.
    /// </summary>
    public async Task<RetentionTickOutcome> ExecuteTickAsync(CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            // H-14: NoOp observable por log; sin candidatos leídos, sin auditoría.
            logger.LogInformation(
                "Job de retención deshabilitado (Retention:DeactivatedUsers:Enabled=false); tick NoOp.");
            return RetentionTickOutcome.DisabledOutcome;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var result = await sender.Send(new RetentionAnonymizationTickCommand(), cancellationToken);

            if (result.IsFailure)
            {
                // El caso de uso reportó un error de dominio: se registra y se reintenta en el
                // próximo ciclo (sin datos de identidad en el log, H-14).
                logger.LogWarning(
                    "El tick de retención terminó con error de dominio ({ErrorCode}); se reintentará en el próximo ciclo.",
                    result.Error.Code);
                return RetentionTickOutcome.FailedOutcome;
            }

            logger.LogInformation(
                "Tick de retención aplicado: examinados={Examined}, anonimizados={Anonymized}, descartados={Skipped}.",
                result.Value.Examined,
                result.Value.Anonymized,
                result.Value.Skipped);

            return new RetentionTickOutcome(
                Executed: true,
                Disabled: false,
                Failed: false,
                Examined: result.Value.Examined,
                Anonymized: result.Value.Anonymized,
                Skipped: result.Value.Skipped);
        }
        catch (OperationCanceledException)
        {
            // Cancelación ordenada del host: se propaga (no es un fallo del job).
            throw;
        }
        catch (Exception exception)
        {
            // H-10: el job NO rompe el host; el siguiente ciclo reintenta (idempotente).
            logger.LogWarning(
                exception,
                "El tick de retención falló ({ExceptionType}); se reintentará en el próximo ciclo.",
                exception.GetType().Name);
            return RetentionTickOutcome.FailedOutcome;
        }
    }

    /// <summary>
    /// Bucle del job: espera <see cref="DefaultPeriod"/> entre ticks hasta la cancelación del
    /// host. El primer tick ocurre tras el primer intervalo (un reinicio del host no fuerza un
    /// barrido inmediato; el criterio de retención es de días, no de horas).
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var timer = new PeriodicTimer(DefaultPeriod);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            await ExecuteTickAsync(cancellationToken);
        }
    }
}
