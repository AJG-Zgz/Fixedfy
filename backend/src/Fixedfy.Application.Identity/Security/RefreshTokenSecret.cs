using System.Security.Cryptography;
using System.Text;

namespace Fixedfy.Application.Identity.Security;

/// <summary>
/// Generación y hash de refresh tokens opacos (spec 002, design §4). 32 bytes aleatorios
/// base64url; en persistencia solo el SHA-256 en hexadecimal minúscula.
/// </summary>
public static class RefreshTokenSecret
{
    public const int TokenSizeBytes = 32;

    public static string Create()
    {
        Span<byte> bytes = stackalloc byte[TokenSizeBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string Hash(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    }
}
