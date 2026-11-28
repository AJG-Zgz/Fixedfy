using Fixedfy.Application.Ports;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fixedfy.Api.Health;

/// <summary>
/// Check de base de datos para <c>/health/ready</c>. Delega en el puerto de Infrastructure y
/// reporta solo un estado: jamás describe la excepción (podría contener host, puerto o usuario).
/// </summary>
public sealed class DatabaseHealthCheck(IDatabaseReadinessProbe probe) : IHealthCheck
{
    /// <summary>Nombre del check en el contrato de salud (<c>checks.database</c>).</summary>
    public const string CheckName = "database";

    private readonly IDatabaseReadinessProbe _probe = probe ?? throw new ArgumentNullException(nameof(probe));

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _probe.IsReadyAsync(cancellationToken).ConfigureAwait(false)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded();
        }
        catch (OperationCanceledException)
        {
            return HealthCheckResult.Degraded();
        }
    }
}
