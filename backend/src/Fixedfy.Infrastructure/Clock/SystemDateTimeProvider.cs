using Fixedfy.Application.Ports;

namespace Fixedfy.Infrastructure.Clock;

/// <summary>
/// Implementación de producción del reloj: delega en <see cref="DateTimeOffset.UtcNow"/>, sin reloj
/// local ni dependencia de la zona horaria del host (spec delta <c>data-platform</c>). Registrada en
/// <c>AddFixedfyInfrastructure</c> como singleton, porque es una fuente de tiempo sin estado.
/// </summary>
public sealed class SystemDateTimeProvider : IDateTimeProvider
{
    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
