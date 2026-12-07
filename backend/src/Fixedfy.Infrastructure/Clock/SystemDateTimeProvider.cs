using Fixedfy.Application.Ports;

namespace Fixedfy.Infrastructure.Clock;

/// <summary>
/// Implementación de producción del reloj: delega en <see cref="DateTimeOffset.UtcNow"/>, sin reloj
/// local ni dependencia de la zona horaria del host (spec delta <c>data-platform</c>). Registrada en
/// <c>AddFixedfyInfrastructure</c> como singleton, porque es una fuente de tiempo sin estado.
/// </summary>
/// <remarks>
/// Implementa los DOS puertos de reloj existentes —<see cref="Fixedfy.Application.Ports.IDateTimeProvider"/>
/// (capa Application) y <see cref="Fixedfy.Domain.Abstractions.IDateTimeProvider"/> (shared kernel
/// usado por <c>Fixedfy.Domain.Identity</c>)— sobre la MISMA instancia registrada en DI. Evita dos
/// relojes distintos en una misma petición.
/// </remarks>
public sealed class SystemDateTimeProvider
    : Fixedfy.Application.Ports.IDateTimeProvider, Fixedfy.Domain.Abstractions.IDateTimeProvider
{
    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
