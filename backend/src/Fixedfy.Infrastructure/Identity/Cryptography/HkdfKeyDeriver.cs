using System.Security.Cryptography;

namespace Fixedfy.Infrastructure.Identity.Cryptography;

/// <summary>
/// HKDF completo RFC 5869 (Extract + Expand) con HMAC-SHA256 (spec 004, ARCH-01/H-01,
/// SEC-01/S-13). Implementación BCL pura (AGENTS §9: sin dependencias nuevas): el "HKDF" de
/// NET 5+ no es completo en el BCL, así que se implementan las dos fases:
/// <list type="bullet">
/// <item><c>Extract</c>: <c>PRK = HMAC-SHA256(salt, IKM)</c>. El salt es SIEMPRE explícito;
/// cuando el llamante no aporta uno, se usa <c>HashLen</c> ceros (comportamiento especificado
/// por el RFC §2.2, no un default silencioso).</item>
/// <item><c>Expand</c>: bloques encadenados <c>T(i) = HMAC(PRK, T(i-1) || info || i)</c> con
/// <c>info</c> = etiqueta de la subclave (separación de dominios por HKDF, H-01).</item>
/// </list>
/// </summary>
/// <remarks>
/// Se valida contra los vectores oficiales del RFC 5869 (test case 1 y 2, SHA-256) en
/// <c>HkdfKeyDeriverTests</c> (KAT obligatorio, SEC-01/S-13).
/// </remarks>
public static class HkdfKeyDeriver
{
    /// <summary>Tamaño de salida de SHA-256 en bytes.</summary>
    public const int HashLength = 32;

    /// <summary>Longitud máxima de salida de Expand según el RFC 5869 (§2.3): 255 × HashLen.</summary>
    public const int MaxOutputLength = 255 * HashLength;

    /// <summary>
    /// Fase Extract del RFC 5869: <c>PRK = HMAC-SHA256(salt, IKM)</c>. Salt vacío ⇒
    /// explícitamente <c>HashLen</c> ceros (RFC §2.2).
    /// </summary>
    public static byte[] Extract(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt)
    {
        var effectiveSalt = salt.Length > 0 ? salt.ToArray() : new byte[HashLength];
        using var hmac = new HMACSHA256(effectiveSalt);
        return hmac.ComputeHash(ikm.ToArray());
    }

    /// <summary>
    /// Fase Expand del RFC 5869: <c>OKM = T(1) || T(2) || …</c> con
    /// <c>T(i) = HMAC-SHA256(PRK, T(i-1) || info || i)</c> (contador de un byte).
    /// </summary>
    public static byte[] Expand(ReadOnlySpan<byte> prk, ReadOnlySpan<byte> info, int outputLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(outputLength, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(outputLength, MaxOutputLength);

        using var hmac = new HMACSHA256(prk.ToArray());
        var output = new byte[outputLength];
        var previous = Array.Empty<byte>();
        var iterations = (int)Math.Ceiling(outputLength / (double)HashLength);
        var written = 0;
        for (var iteration = 1; iteration <= iterations; iteration++)
        {
            // T(i) = HMAC(PRK, T(i-1) || info || i): el contador es UN byte (§2.3).
            var message = new byte[previous.Length + info.Length + 1];
            previous.CopyTo(message, 0);
            info.CopyTo(message.AsSpan(previous.Length));
            message[^1] = (byte)iteration;
            var block = hmac.ComputeHash(message);

            var toCopy = Math.Min(HashLength, outputLength - written);
            block.AsSpan(0, toCopy).CopyTo(output.AsSpan(written));
            written += toCopy;
            previous = block;
        }

        return output;
    }

    /// <summary>
    /// HKDF completo (Extract → Expand) con salt vacío explícito (ceros, RFC §2.2) y
    /// <paramref name="info"/> como etiqueta de dominio. Es la vía que usan las subclaves
    /// <c>totp-encryption</c> y <c>recovery-mac</c> (H-01).
    /// </summary>
    public static byte[] Derive(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> info, int outputLength)
        => Expand(Extract(ikm, default), info, outputLength);
}
