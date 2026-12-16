using System.Text;

namespace Fixedfy.Infrastructure.Identity.Cryptography;

/// <summary>
/// Codificación Base32 RFC 4648 (§6, alfabeto A-Z 2-7, con y sin relleno) propia, BCL pura
/// (spec 004, D9/D5: sin dependencias nuevas). La usa <c>TotpSecretGenerator</c> (160 bits →
/// 32 caracteres sin relleno) y <c>Rfc6238TotpVerifier</c> para decodificar el secreto.
/// </summary>
/// <remarks>
/// El decodificador acepta MAYÚSCULAS y minúsculas y el relleno opcional (<c>=</c>), lo que
/// permite cargar secretos de gestores externos que sí lo añaden; jamás espacios intermedios.
/// Los errores de formato se señalan con <see cref="FormatException"/> (el llamante decide la
/// política — el verificador TOTP devuelve <c>false</c> ante secreto malformado, sin oráculo).
/// </remarks>
public static class Base32
{
    /// <summary>Alfabeto canónico RFC 4648 (§6): A-Z, 2-7 (sin 0/1/8/9 por ambigüedad visual).</summary>
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>
    /// Codifica <paramref name="data"/> en Base32 RFC 4648. Con <paramref name="pad"/> el
    /// relleno sigue la regla del RFC (bloques de 8 caracteres, 1/3/4/6 caracteres <c>=</c>).
    /// </summary>
    public static string Encode(ReadOnlySpan<byte> data, bool pad = true)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        // Bloques de 5 bytes → 8 caracteres; se acumula un buffer de bits de 40 bits por bloque.
        var outputLength = pad
            ? (int)Math.Ceiling(data.Length / 5d) * 8
            : (int)Math.Ceiling(data.Length * 8 / 5d);

        var chars = new char[outputLength];
        var charIndex = 0;
        var bitBuffer = 0L;
        var bitCount = 0;

        foreach (var octet in data)
        {
            bitBuffer = (bitBuffer << 8) | octet;
            bitCount += 8;
            while (bitCount >= 5)
            {
                chars[charIndex++] = Alphabet[(int)((bitBuffer >> (bitCount - 5)) & 0x1F)];
                bitCount -= 5;
            }
        }

        if (bitCount > 0)
        {
            // Grupo final parcial: ceros por la derecha (RFC 4648 §6: "pad bits" = 0).
            chars[charIndex++] = Alphabet[(int)((bitBuffer << (5 - bitCount)) & 0x1F)];
        }

        if (pad)
        {
            while (charIndex < outputLength)
            {
                chars[charIndex++] = '=';
            }
        }

        return new string(chars, 0, charIndex);
    }

    /// <summary>
    /// Decodifica Base32 RFC 4648. Acepta mayúsculas/minúsculas y relleno opcional; rechaza
    /// cualquier otro carácter con <see cref="FormatException"/> (fail-closed ante secreto
    /// corrupto: el verificador TOTP lo traduce a <c>false</c>).
    /// </summary>
    public static byte[] Decode(string encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded))
        {
            throw new FormatException("La cadena Base32 está vacía.");
        }

        // Sin relleno y en mayúsculas: el alfabeto canónico es A-Z 2-7 (§6); se normaliza la
        // entrada (gestores externos pueden emitir minúsculas). El relleno solo puede aparecer
        // al final: un '=' intermedio falla en el chequeo de alfabeto.
        var trimmed = encoded.TrimEnd('=');
        if (trimmed.Length == 0)
        {
            throw new FormatException("La cadena Base32 está vacía.");
        }

        var bits = 0;
        var bitCount = 0;
        var output = new List<byte>(trimmed.Length * 5 / 8 + 1);
        foreach (var symbol in trimmed)
        {
            var value = Alphabet.IndexOf(char.ToUpperInvariant(symbol), StringComparison.Ordinal);
            if (value < 0)
            {
                throw new FormatException($"Carácter Base32 inválido: '{symbol}'.");
            }

            bits = (bits << 5) | value;
            bitCount += 5;
            if (bitCount >= 8)
            {
                output.Add((byte)(bits >> (bitCount - 8)));
                bitCount -= 8;
            }
        }

        // Los bits sobrantes son ceros de relleno (RFC 4648 §6); por construcción no pueden
        // formar un byte completo, así que se descartan sin validarlos (sin oráculo útil).
        return [.. output];
    }
}
