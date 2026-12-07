using System.Security.Cryptography;
using System.Text;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Identity;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Hash Argon2id (RFC 9106) con parámetros OWASP: memoria 64 MiB, 3 iteraciones, paralelismo 4,
/// sal 16 B (spec 002, tarea 2.1). Formato autodescriptivo:
/// <c>argon2id${iterations}${memoryKb}${parallelism}${saltB64}${hashB64}</c>.
/// </summary>
public sealed class Argon2PasswordHasher(IOptions<Argon2Options> options) : IPasswordHasher
{
    internal const string Prefix = "argon2id";
    private const int HashSizeBytes = 32;

    private readonly Argon2Options _options = options.Value;

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var salt = RandomNumberGenerator.GetBytes(_options.SaltSize);
        var hash = Derive(password, salt, _options.Iterations, _options.MemoryKb, _options.Parallelism);

        return string.Join(
            '$',
            Prefix,
            _options.Iterations,
            _options.MemoryKb,
            _options.Parallelism,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public bool Verify(string password, string hash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(hash))
        {
            return false;
        }

        var parts = hash.Split('$');
        if (parts.Length != 6 || parts[0] != Prefix)
        {
            return false;
        }

        if (!int.TryParse(parts[1], out var iterations)
            || !int.TryParse(parts[2], out var memoryKb)
            || !int.TryParse(parts[3], out var parallelism))
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[4]);
            expected = Convert.FromBase64String(parts[5]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Derive(password, salt, iterations, memoryKb, parallelism);

        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Derive(string password, byte[] salt, int iterations, int memoryKb, int parallelism)
    {
        using var argon2 = new Konscious.Security.Cryptography.Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            Iterations = iterations,
            MemorySize = memoryKb,
            DegreeOfParallelism = parallelism,
        };

        return argon2.GetBytes(HashSizeBytes);
    }
}
