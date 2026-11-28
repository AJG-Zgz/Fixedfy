using Fixedfy.Application.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fixedfy.Api.Health;

/// <summary>
/// Check de almacenamiento para <c>/health/ready</c> sobre el puerto <see cref="IFileStorage"/>.
/// No expone rutas físicas: la prueba de writability usa una sonda interna del proveedor.
/// </summary>
public sealed class StorageHealthCheck(IFileStorage fileStorage) : IHealthCheck
{
    /// <summary>Nombre del check en el contrato de salud (<c>checks.storage</c>).</summary>
    public const string CheckName = "storage";

    private readonly IFileStorage _fileStorage = fileStorage ?? throw new ArgumentNullException(nameof(fileStorage));

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _fileStorage.TestConnectionAsync(cancellationToken).ConfigureAwait(false)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded();
        }
        catch (OperationCanceledException)
        {
            return HealthCheckResult.Degraded();
        }
    }
}
