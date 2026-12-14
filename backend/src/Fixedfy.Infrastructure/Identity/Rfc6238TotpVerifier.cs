using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure.Identity.Cryptography;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Verificación TOTP RFC 6238 (spec 004, D5/S-06): HMAC-SHA1, 6 dígitos, período de 30 s y
/// ventana de tolerancia ±1 paso (drift ≤ 30 s). Implementación BCL pura; el reloj entra por
/// parámetro (<c>DateTimeOffset now</c> que firma el puerto — testeable, AGENTS §4).
/// </summary>
/// <remarks>
/// <para>
/// <b>S-06 (tiempo constante)</b>: la comparación del código propuesto contra el esperado usa
/// <c>CryptographicOperations.FixedTimeEquals</c>. El código esperado se compara como SU
/// representación ASCII de 6 dígitos (incluye ceros a la izquierda); un código malformado
/// devuelve <c>false</c> de inmediato (no revela más que la propia malformación).
/// </para>
/// <para>
/// <b>S-10 (decisión de diseño)</b>: NO se rechaza el reuso de un código dentro de la ventana
/// (Application es dueña del flujo; ver <c>ITotpVerifier</c>).
/// </para>
/// <para>
/// Los vectores oficiales del RFC 6238 (§B, seed SHA1) fijan el KAT en
/// <c>Rfc6238TotpVerifierTests</c>; los códigos de 8 dígitos del RFC se adaptan a 6 con el
/// MISMO entero truncado módulo 10⁶ (el RFC define la variabilidad por el dígito de longitud).
/// </para>
/// </remarks>
public sealed class Rfc6238TotpVerifier : ITotpVerifier
{
    /// <summary>Dígitos del código (spec 004/D5: 6).</summary>
    public const int DigitCount = 6;

    /// <summary>Período del contador T0/T1 (RFC 6238 §5.1: 30 segundos).</summary>
    public const int PeriodSeconds = 30;

    /// <summary>Pasos de tolerancia a drift (±1 = 30 s en total).</summary>
    public const int WindowSteps = 1;

    public bool Verify(string base32Secret, string code, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(base32Secret))
        {
            return false;
        }

        // Secreto malformado ⇒ false (fail-closed, sin oráculo y sin explotar).
        byte[] secret;
        try
        {
            secret = Base32.Decode(base32Secret);
        }
        catch (FormatException)
        {
            return false;
        }

        var normalized = NormalizeCode(code);
        if (normalized is null)
        {
            return false;
        }

        var candidate = Encoding.ASCII.GetBytes(normalized);
        var counter = now.ToUnixTimeSeconds() / PeriodSeconds;

        // Ventana ±1 (S-06): cada comparación es en tiempo constante; el bucle es fijo.
        for (var offset = -WindowSteps; offset <= WindowSteps; offset++)
        {
            var expected = Encoding.ASCII.GetBytes(ComputeCode(secret, counter + offset));
            if (CryptographicOperations.FixedTimeEquals(expected, candidate))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Normaliza el código propuesto: trim y EXACTAMENTE 6 dígitos (el TOTP de 6 dígitos
    /// siempre puede empezar por 0). <see langword="null"/> = no es un código válido.
    /// </summary>
    internal static string? NormalizeCode(string? code)
    {
        var trimmed = code?.Trim();
        if (trimmed is null || trimmed.Length != DigitCount)
        {
            return null;
        }

        foreach (var symbol in trimmed)
        {
            if (symbol is < '0' or > '9')
            {
                return null;
            }
        }

        return trimmed;
    }

    /// <summary>
    /// Código HOTP RFC 4226 con el contador dado (TOTP = HOTP sobre el contador de tiempo):
    /// HMAC-SHA1 sobre el contador en 8 bytes big-endian, truncado dinámico (§5.3) y módulo
    /// 10⁶ con ceros a la izquierda.
    /// </summary>
    internal static string ComputeCode(byte[] secret, long counter)
    {
        var message = new byte[8];
        var bigEndian = counter;
        for (var index = 7; index >= 0; index--)
        {
            message[index] = (byte)bigEndian;
            bigEndian >>= 8;
        }

        using var hmac = new HMACSHA1(secret);
        var hash = hmac.ComputeHash(message);

        // Truncado dinámico RFC 4226 §5.3: el offset lo da el nibble bajo del último byte.
        var offset = hash[^1] & 0x0F;
        var binary =
            ((hash[offset] & 0x7F) << 24)
            | (hash[offset + 1] << 16)
            | (hash[offset + 2] << 8)
            | hash[offset + 3];

        return (binary % 1_000_000).ToString(CultureInfo.InvariantCulture).PadLeft(DigitCount, '0');
    }
}
