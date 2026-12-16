using System.Globalization;
using System.Security.Cryptography;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Generador TOTP RFC 6238 para tests (HMAC-SHA1, 6 dígitos, período 30 s, sin ventana: la ±1 la
/// aplica el verificador del producto). Replica el algoritmo de <c>Rfc6238TotpVerifier</c> a partir
/// del secreto Base32 EN CLARO que <c>POST /me/2fa/setup</c> devuelve al cliente: así los tests
/// ejercitan el flujo HTTP real sin tocar el secreto persistido (cifrado en BD).
/// </summary>
public static class TestTotp
{
    /// <summary>Dígitos del código (producto: 6).</summary>
    public const int DigitCount = 6;

    /// <summary>Período del contador (RFC 6238 §5.1: 30 segundos).</summary>
    public const int PeriodSeconds = 30;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>
    /// Calcula el código TOTP del secreto Base32 (RFC 4648, con o sin relleno, mayúsculas) en el
    /// instante dado. El truncado dinámico (RFC 4226 §5.3) es idéntico al del producto.
    /// </summary>
    public static string Compute(string base32Secret, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base32Secret);

        var secret = DecodeBase32(base32Secret);

        var counter = (long)(now.ToUnixTimeSeconds() / PeriodSeconds);
        Span<byte> counterBytes = stackalloc byte[8];
        for (var i = 0; i < 8; i++)
        {
            counterBytes[7 - i] = (byte)((ulong)counter >> (8 * i));
        }

        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(secret, counterBytes, hash);

        var offset = hash[^1] & 0x0F;
        var binary =
            ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);

        return (binary % (int)Math.Pow(10, DigitCount))
            .ToString(CultureInfo.InvariantCulture)
            .PadLeft(DigitCount, '0');
    }

    private static byte[] DecodeBase32(string value)
    {
        var bits = 0;
        var bitCount = 0;
        var output = new List<byte>();

        foreach (var character in value.TrimEnd('=').ToUpperInvariant())
        {
            var index = Alphabet.IndexOf(character);
            if (index < 0)
            {
                throw new FormatException($"Carácter Base32 no válido: '{character}'.");
            }

            bits = (bits << 5) | index;
            bitCount += 5;
            if (bitCount >= 8)
            {
                output.Add((byte)((bits >> (bitCount - 8)) & 0xFF));
                bitCount -= 8;
            }
        }

        return [.. output];
    }
}

