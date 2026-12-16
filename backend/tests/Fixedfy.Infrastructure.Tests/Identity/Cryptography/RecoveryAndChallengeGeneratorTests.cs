using System.Text.RegularExpressions;
using Fixedfy.Infrastructure.Identity;

namespace Fixedfy.Infrastructure.Tests.Identity.Cryptography;

/// <summary>
/// Generadores de material opaco (spec 004, D6/S-07/H-18): códigos de recuperación
/// (<c>xxxxx-xxxxx</c>, A-Z0-9 ≈50 bits, normalización idéntica en Generate y Hash, hash
/// estable con la subclave <c>recovery-mac</c>) y token de challenge (32 bytes base64url,
/// ≥128 bits).
/// </summary>
public sealed class RecoveryAndChallengeGeneratorTests
{
    // ---------- Códigos de recuperación (D6/H-18) ----------

    /// <summary>Formato exacto: 10 códigos <c>^[A-Z0-9]{5}-[A-Z0-9]{5}$</c> y 10 hashes hex
    /// minúscula de 64 (HMAC-SHA256), en el MISMO orden.</summary>
    [Fact]
    public void Generate_DefaultBlock_HasTenCodesInExactFormat()
    {
        var generator = CreateGenerator();
        var block = generator.Generate(RecoveryCodeGeneratorDefaultCount);

        Assert.Equal(RecoveryCodeGeneratorDefaultCount, block.PlaintextCodes.Count);
        Assert.Equal(RecoveryCodeGeneratorDefaultCount, block.Hashes.Count);

        var format = new Regex("^[A-Z0-9]{5}-[A-Z0-9]{5}$", RegexOptions.Compiled);
        Assert.All(block.PlaintextCodes, code => Assert.Matches(format, code));

        var hashFormat = new Regex("^[0-9a-f]{64}$", RegexOptions.Compiled);
        Assert.All(block.Hashes, hash => Assert.Matches(hashFormat, hash));
    }

    /// <summary>H-18 (contrato del puerto): el hash de un código EN CLARO generado coincide con
    /// el hash persistido del bloque — la normalización es LA MISMA en Generate y Hash.</summary>
    [Fact]
    public void Hash_PlaintextFromGenerate_MatchesBlockHash()
    {
        var generator = CreateGenerator();
        var block = generator.Generate(RecoveryCodeGeneratorDefaultCount);

        for (var index = 0; index < block.Hashes.Count; index++)
        {
            Assert.Equal(block.Hashes[index], generator.Hash(block.PlaintextCodes[index]));
        }
    }

    /// <summary>Normalización: guion, mayúsculas/minúsculas y espacios son equivalentes.</summary>
    [Fact]
    public void Hash_IsInvariantToCaseDashesAndWhitespace()
    {
        var generator = CreateGenerator();

        var canonical = generator.Hash("ABCDE-FGHIJ");
        Assert.Equal(canonical, generator.Hash("abcdefghij"));
        Assert.Equal(canonical, generator.Hash("abcde-fghij"));
        Assert.Equal(canonical, generator.Hash("  ABCDEFGHIJ  "));
    }

    /// <summary>Códigos distintos ⇒ hashes distintos (el hash no colisiona trivialemente).</summary>
    [Fact]
    public void Hash_DifferentCodes_Differ()
    {
        var generator = CreateGenerator();

        Assert.NotEqual(generator.Hash("ABCDE-FGHIJ"), generator.Hash("ABCDE-FGHIK"));
    }

    /// <summary>Dos bloques generados son distintos (no-determinismo del generador aleatorio):
    /// un bloque reutilizado sería un código de vuelta universal.</summary>
    [Fact]
    public void Generate_TwoBlocks_AreDifferent()
    {
        var generator = CreateGenerator();
        var first = generator.Generate(RecoveryCodeGeneratorDefaultCount);
        var second = generator.Generate(RecoveryCodeGeneratorDefaultCount);

        Assert.NotEqual(first.PlaintextCodes, second.PlaintextCodes);
    }

    /// <summary>Entropía estadística razonable (H-18: ≈50 bits por código): dentro de un bloque
    /// los 10 códigos son únicos y el alfabeto se reparte (100 símbolos de 36 posibles cubren
    /// una mayoría del alfabeto).</summary>
    [Fact]
    public void Generate_Block_EntropyIsReasonable()
    {
        var generator = CreateGenerator();
        var block = generator.Generate(RecoveryCodeGeneratorDefaultCount);

        Assert.Equal(
            RecoveryCodeGeneratorDefaultCount,
            block.PlaintextCodes.Distinct(StringComparer.Ordinal).Count());

        var symbolsUsed = string.Concat(block.PlaintextCodes)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Distinct()
            .Count();
        Assert.True(
            symbolsUsed >= 20,
            $"El reparto del alfabeto es sospechosamente bajo: {symbolsUsed} símbolos de 36.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Generate_NonPositiveCount_Throws(int count)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateGenerator().Generate(count));
    }

    private const int RecoveryCodeGeneratorDefaultCount = 10;

    private static RecoveryCodeGenerator CreateGenerator() =>
        new(new Fixedfy.Infrastructure.Identity.Cryptography.TwoFactorKeyMaterial(
            Microsoft.Extensions.Options.Options.Create(
                new Fixedfy.Infrastructure.Identity.Cryptography.TwoFactorKeyOptions
                {
                    EncryptionKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
                })));

    // ---------- Token de challenge (S-07) ----------

    /// <summary>32 bytes ⇒ 43 caracteres base64url (sin relleno), alfabeto [A-Za-z0-9_-].</summary>
    [Fact]
    public void CreateToken_HasExpectedLengthAndAlphabet()
    {
        var generator = new ChallengeTokenGenerator();

        var token = generator.CreateToken();

        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
    }

    /// <summary>El token decodifica a EXACTAMENTE 32 bytes (256 bits ≥ 128, S-07). El relleno
    /// base64 se reconstituye al decodificar (el token viaja sin '=').</summary>
    [Fact]
    public void CreateToken_DecodesTo32RandomBytes()
    {
        var generator = new ChallengeTokenGenerator();

        var token = generator.CreateToken();
        var base64 = token.Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4); // relleno canónico (43 chars ⇒ 1 '=')
        var bytes = Convert.FromBase64String(base64);

        Assert.Equal(ChallengeTokenGenerator.TokenSizeBytes, bytes.Length);
    }

    /// <summary>Entropía: 50 tokens consecutivos son todos distintos (32 bytes aleatorios).</summary>
    [Fact]
    public void CreateToken_ManyTokens_AllDistinct()
    {
        var generator = new ChallengeTokenGenerator();

        var tokens = Enumerable.Range(0, 50).Select(_ => generator.CreateToken()).ToList();

        Assert.Equal(50, tokens.Distinct(StringComparer.Ordinal).Count());
    }
}
