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
    /// <summary>Tamaño fijo del conjunto de semáforos a rayas (striped locks) del incremento.</summary>
    private const int GateCount = 64;

    /// <summary>
    /// BK-01 (AUD-01): el ciclo read-modify-write sobre <see cref="IDistributedCache"/>
    /// (GetString→deserializar→Add→SetString) NO es atómico: dos peticiones concurrentes podían
    /// leer el mismo snapshot y el último write descartaba el incremento del otro (lost update),
    /// dejando pasar MÁS de <c>maxRequests</c> en una ráfaga concurrente. Sin dependencias nuevas
    /// (AGENTS §9), el incremento se SERIALIZA por clave con un conjunto fijo de semáforos a
    /// rayas: la misma partición SIEMPRE cae en el mismo semáforo (hash estable dentro del
    /// proceso) y el tamaño es constante — sin crecimiento con el número de claves (el atacante
    /// no crea memoria al variar email/IP). Claves distintas solo comparten gate si colisionan
    /// (inofensivo: solo ceden algo de paralelismo entre claves). El lock es IN-PROCESO: para
    /// multi-instancia el requisito sigue siendo el almacén distribuido real (F-03/Redis,
    /// DEFERRED a despliegue en security-triage.md) — aquí se elimina la carrera local que era la
    /// evidencia del hallazgo y se mantiene el contrato/firma de <see cref="IRateLimiter"/>.
    /// </summary>
    private static readonly SemaphoreSlim[] Gates =
        Enumerable.Range(0, GateCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<RateLimitDecision> CheckAsync(
        string partitionKey,
        int maxRequests,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRequests);

        // Serialización del read-modify-write por partición (BK-01): el lock cubre leer,
        // deserializar, decidir y escribir; el fail-closed y el release (finally) intactos.
        var gate = Gates[(int)((uint)partitionKey.GetHashCode() % GateCount)];
        await gate.WaitAsync(cancellationToken);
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
        finally
        {
            gate.Release();
        }
    }
}
