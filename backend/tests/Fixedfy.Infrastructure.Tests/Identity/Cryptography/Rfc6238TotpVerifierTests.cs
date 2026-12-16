using System.Text;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Identity.Cryptography;

namespace Fixedfy.Infrastructure.Tests.Identity.Cryptography;

/// <summary>
/// Verificador TOTP RFC 6238 (spec 004, D5/S-06): VECTORES OFICIALES del RFC (§B, seed SHA1,
/// 160 bits) adaptados a 6 dígitos (el RFC publica 8; el entero truncado es el mismo y el RFC
/// define la longitud como módulo 10^d — aquí módulo 10⁶), tolerancia a drift ±1 paso y
/// rechazo de entradas malformadas (fail-closed, sin oráculo).
/// </summary>
public sealed class Rfc6238TotpVerifierTests
{
    /// <summary>Seed ASCII del RFC 6238 §B ("12345678901234567890", 20 bytes = 160 bits) en
    /// Base32 sin relleno (vector petrificado, verificado en Base32Tests).</summary>
    private const string SeedBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private readonly Rfc6238TotpVerifier _verifier = new();

    private static DateTimeOffset AtUnixSeconds(long unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds);

    // ---------- Vectores oficiales RFC 6238 §B (SHA1, 6 dígitos = módulo 10⁶ del truncado) ----------

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Verify_Rfc6238OfficialVectors_Accepts(long unixTime, string code)
    {
        Assert.True(_verifier.Verify(SeedBase32, code, AtUnixSeconds(unixTime)));
    }

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Verify_WrongCodeAtVectorTime_Rejects(long unixTime, string correctCode)
    {
        // Código "vecino" determinista (sumando 1 módulo 10⁶, manteniendo 6 dígitos): nunca es
        // el correcto en la ventana (la ventana ±1 usa códigos de T±30 con truncados distintos).
        var wrong = (long.Parse(correctCode) + 1) % 1_000_000;
        var wrongCode = wrong.ToString("D6");

        Assert.False(_verifier.Verify(SeedBase32, wrongCode, AtUnixSeconds(unixTime)));
    }

    // ---------- Ventana ±1 (drift ≤ 30 s) ----------

    /// <summary>El código de T=1111111109 es válido en [T-30, T+30] (pasos adyacentes) y deja
    /// de serlo en T±60 (más de un paso de drift, US-2/D5). Fronteras POSITIVAS: con el vector
    /// T=59 y timestamps negativos la división entera del contador degrada a un paso dentro de
    /// la ventana (tiempos pre-1970 no son un caso de uso).</summary>
    [Fact]
    public void Verify_WindowTolerance_AcceptsAdjacentStepsOnly()
    {
        const long vectorTime = 1111111109L;
        const string code = "081804";

        Assert.True(_verifier.Verify(SeedBase32, code, AtUnixSeconds(vectorTime - 30))); // paso anterior
        Assert.True(_verifier.Verify(SeedBase32, code, AtUnixSeconds(vectorTime + 30))); // paso siguiente
        Assert.False(_verifier.Verify(SeedBase32, code, AtUnixSeconds(vectorTime - 60))); // 2 pasos atrás
        Assert.False(_verifier.Verify(SeedBase32, code, AtUnixSeconds(vectorTime + 60))); // 2 pasos adelante
    }

    // ---------- Normalización y fallos cerrados ----------

    [Theory]
    [InlineData(" 287082 ")] // espacios en blanco: recortados
    [InlineData("287082\r")] // CR de un textarea móvil
    [InlineData("287082\n")]
    public void Verify_TrimsSurroundingWhitespace(string code)
    {
        Assert.True(_verifier.Verify(SeedBase32, code, AtUnixSeconds(59)));
    }

    [Theory]
    [InlineData("28708")] // 5 dígitos
    [InlineData("2870822")] // 7 dígitos
    [InlineData("28708a")] // letra
    [InlineData("")] // vacío
    [InlineData(null)] // nulo
    public void Verify_MalformedCode_FailsClosed(string? code)
    {
        Assert.False(_verifier.Verify(SeedBase32, code!, AtUnixSeconds(59)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("no-base32!!")]
    [InlineData("MZXW6YTB0")] // '0' fuera del alfabeto
    public void Verify_MalformedSecret_FailsClosed(string secret)
    {
        Assert.False(_verifier.Verify(secret, "287082", AtUnixSeconds(59)));
    }

    [Fact]
    public void Verify_NullSecret_FailsClosed()
    {
        Assert.False(_verifier.Verify(null!, "287082", AtUnixSeconds(59)));
    }

    /// <summary>Un secreto DISTINTO (160 bits aleatorios) no verifica el código del seed: el
    /// verificador no es universal, depende del secreto enrolado.</summary>
    [Fact]
    public void Verify_DifferentSecret_Rejects()
    {
        var otherSeed = Base32.Encode(Encoding.ASCII.GetBytes("09876543210987654321"), pad: false);

        Assert.False(_verifier.Verify(otherSeed, "287082", AtUnixSeconds(59)));
    }
}
