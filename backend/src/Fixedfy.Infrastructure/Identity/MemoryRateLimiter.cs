using System.Text.Json;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Abstractions;
using Microsoft.Extensions.Caching.Distributed;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Rate limiter de ventana deslizante sobre <see cref="IDistributedCache"/> (spec 002, tarea 2.4).
/// Clave: <c>ratelimit:login:{ip}:{email}</c>. Fail-closed: cualquier error del almacén se traduce
/// a <see cref="RateLimiterUnavailableException"/> y el login se deniega (design §5).
/// </summary>
public sealed class MemoryRateLimiter(IDistributedCache cache, IDateTimeProvider clock) : IRateLimiter
{
    public async Task<RateLimitDecision> CheckAsync(
        string partitionKey,
        int maxRequests,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRequests);

        try
        {
            var key = "fixedfy:" + partitionKey;
            var now = clock.UtcNow.ToUnixTimeMilliseconds();
            var threshold = now - (long)window.TotalMilliseconds;

            var raw = await cache.GetStringAsync(key, cancellationToken);
            var stamps = string.IsNullOrEmpty(raw)
                ? new List<long>()
                : JsonSerializer.Deserialize<List<long>>(raw) ?? [];

            stamps.RemoveAll(timestamp => timestamp <= threshold);

            if (stamps.Count >= maxRequests)
            {
                var retryAfterMs = Math.Max(1, stamps[0] - threshold);
                return RateLimitDecision.Deny(TimeSpan.FromMilliseconds(retryAfterMs));
            }

            stamps.Add(now);

            await cache.SetStringAsync(
                key,
                JsonSerializer.Serialize(stamps),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = window },
                cancellationToken);

            return RateLimitDecision.Allow(maxRequests - stamps.Count);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new RateLimiterUnavailableException(exception);
        }
    }
}
