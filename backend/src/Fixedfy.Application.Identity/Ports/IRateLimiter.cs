namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Rate limiter de login (ventana deslizante). La implementación debe ser fail-closed:
/// si el almacén de contadores falla, lanza <see cref="RateLimiterUnavailableException"/>.
/// </summary>
public interface IRateLimiter
{
    Task<RateLimitDecision> CheckAsync(
        string partitionKey,
        int maxRequests,
        TimeSpan window,
        CancellationToken cancellationToken = default);
}

public readonly record struct RateLimitDecision(bool IsAllowed, int Remaining, TimeSpan RetryAfter)
{
    public static RateLimitDecision Allow(int remaining) => new(true, remaining, TimeSpan.Zero);

    public static RateLimitDecision Deny(TimeSpan retryAfter) => new(false, 0, retryAfter);
}

/// <summary>El almacén del rate limiter no está disponible: la petición se deniega (fail-closed).</summary>
public sealed class RateLimiterUnavailableException : Exception
{
    public RateLimiterUnavailableException()
        : base("Rate limiter store is unavailable")
    {
    }

    public RateLimiterUnavailableException(Exception innerException)
        : base("Rate limiter store is unavailable", innerException)
    {
    }
}
