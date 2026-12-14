using System.Text;
using Fixedfy.Infrastructure.Identity.Cryptography;

namespace Fixedfy.Infrastructure.Tests.Identity.Cryptography;

/// <summary>
/// Codificación Base32 RFC 4648 propia (spec 004, D5/D9): vectores oficiales de §10 (con
/// relleno), secreto TOTP sin relleno, round-trip, límites y errores de formato.
/// </summary>
public sealed class Base32Tests
{
    // ---------- Vectores RFC 4648 §10 (con relleno canónico) ----------

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY======")]
    [InlineData("fo", "MZXQ====")]
    [InlineData("foo", "MZXW6===")]
    [InlineData("foob", "MZXW6YQ=")]
    [InlineData("foobar", "MZXW6YTBOI======")]
    public void Encode_Rfc4648Section10Vectors_Match(string plaintext, string expected)
    {
        Assert.Equal(expected, Base32.Encode(Encoding.ASCII.GetBytes(plaintext)));
    }

    [Theory]
    [InlineData("f", "MY======")]
    [InlineData("fo", "MZXQ====")]
    [InlineData("foo", "MZXW6===")]
    [InlineData("foob", "MZXW6YQ=")]
    [InlineData("foobar", "MZXW6YTBOI======")]
    public void Decode_Rfc4648Section10Vectors_Match(string expected, string encoded)
    {
        Assert.Equal(Encoding.ASCII.GetBytes(expected), Base32.Decode(encoded));
    }

    /// <summary>La cadena VACÍA no es un secreto válido: el decodificador la rechaza de forma
    /// consistente (fallo cerrado; el RFC admite "" pero un secreto vacío no tiene sentido en
    /// el dominio de 2FA).</summary>
    [Fact]
    public void Decode_EmptyInput_ThrowsFormat() => Assert.Throws<FormatException>(() => Base32.Decode(""));

    // ---------- Secretos TOTP (160 bits → 32 caracteres sin relleno) ----------

    /// <summary>El seed ASCII del RFC 6238 codificado sin relleno produce 32 caracteres y es
    /// estable (fijado; lo consume Rfc6238TotpVerifierTests como vector).</summary>
    [Fact]
    public void Encode_Rfc6238Seed_ProducesUnpadded32Characters()
    {
        var encoded = Base32.Encode(Encoding.ASCII.GetBytes("12345678901234567890"), pad: false);

        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", encoded);
        Assert.Equal(32, encoded.Length);
        Assert.DoesNotContain('=', encoded);
    }

    /// <summary>Round-trip completo: 20 bytes aleatorios codificados SIN relleno se decodifican
    /// idénticos (camino real del generador de secretos → verificador).</summary>
    [Fact]
    public void Decode_UnpaddedRoundTrip_PreservesBytes()
    {
        var bytes = new byte[20];
        Random.Shared.NextBytes(bytes);

        var encoded = Base32.Encode(bytes, pad: false);

        Assert.Equal(32, encoded.Length);
        Assert.Equal(bytes, Base32.Decode(encoded));
    }

    /// <summary>El decodificador es tolerante al caso (gestores externos emiten minúsculas) y
    /// al relleno opcional.</summary>
    [Fact]
    public void Decode_AcceptsLowercaseAndOptionalPadding()
    {
        var bytes = Encoding.ASCII.GetBytes("foobar");

        Assert.Equal(bytes, Base32.Decode("mzxw6ytboi"));
        Assert.Equal(bytes, Base32.Decode("MZXW6YTBOI======"));
        Assert.Equal(bytes, Base32.Decode("mzxw6ytboi======"));
    }

    // ---------- Errores de formato (fail-closed) ----------

    [Theory]
    [InlineData("MZXW6YTB0")] // '0' no pertenece al alfabeto A-Z 2-7
    [InlineData("MZ=W6YTB")] // '=' intermedio
    [InlineData("MZXW6YTB1")]
    [InlineData("MZXW6YTB8")]
    [InlineData("MZXW6YTB9")]
    public void Decode_InvalidCharacters_ThrowsFormat(string encoded)
    {
        Assert.Throws<FormatException>(() => Base32.Decode(encoded));
    }

    [Fact]
    public void Decode_EmptyOrOnlyPadding_ThrowsFormat()
    {
        Assert.Throws<FormatException>(() => Base32.Decode("======="));
        Assert.Throws<FormatException>(() => Base32.Decode("   "));
    }

    [Fact]
    public void Encode_EmptyInput_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, Base32.Encode(Array.Empty<byte>()));
        Assert.Equal(string.Empty, Base32.Encode(Array.Empty<byte>(), pad: false));
    }
}
