using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Identity.Security;

/// <summary>
/// Partición del rate limiter: clave, tope y ventana (doble partición = varias entradas).
/// </summary>
public readonly record struct RateLimitPartition(string Key, int MaxRequests, TimeSpan Window);

/// <summary>
/// Aplicación fail-closed del rate limiter para los comandos de 2FA/privacidad (spec 004): si el
/// almacén de contadores falla, la petición se deniega (<see cref="AuthErrors.RateLimiterUnavailable"/>);
/// si una partición deniega, se devuelve <see cref="AuthErrors.RateLimitExceeded"/> (429 +
/// Retry-After lo resuelve Api). TODAS las particiones se consumen en orden (una denegación
/// corta, el resto de particiones ya habrán sido consultadas: mismas llamadas que en 002/003).
/// </summary>
public static class RateLimitGate
{
    public static async Task<Error?> EnforceAsync(
        IRateLimiter limiter,
        IReadOnlyList<RateLimitPartition> partitions,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var partition in partitions)
            {
                var decision = await limiter.CheckAsync(
                    partition.Key, partition.MaxRequests, partition.Window, cancellationToken);

                if (!decision.IsAllowed)
                {
                    return AuthErrors.RateLimitExceeded;
                }
            }

            return null;
        }
        catch (RateLimiterUnavailableException)
        {
            return AuthErrors.RateLimiterUnavailable;
        }
    }
}
