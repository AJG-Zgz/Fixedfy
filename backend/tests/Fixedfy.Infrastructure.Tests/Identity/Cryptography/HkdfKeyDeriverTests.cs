using System.Text;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Infrastructure.Identity.Cryptography;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Identity.Cryptography;

/// <summary>
/// KAT de HKDF (spec 004, SEC-01/S-13; ARCH-01/H-01): Extract + Expand verificados contra los
/// VECTORES OFICIALES del RFC 5869 (test cases 1-3, SHA-256) y contra los vectores propios
/// FIJADOS de las subclaves <c>totp-encryption</c> / <c>recovery-mac</c> (master key de prueba
/// 0x00..0x1f; los valores esperados se calcularon con una implementación independiente del
/// RFC 5869 y quedan petrificados aquí — cualquier cambio de algoritmo/etiqueta los rompe).
/// </summary>
public sealed class HkdfKeyDeriverTests
{
    // ---------- Vectores RFC 5869 (SHA-256) ----------

    /// <summary>RFC 5869 A.2, Test Case 1 (SHA-256): salt/info no vacíos, salida de 42 bytes.</summary>
    [Fact]
    public void ExtractExpand_Rfc5869TestCase1_MatchesOfficialOkm()
    {
        var ikm = new byte[22];
        Array.Fill(ikm, (byte)0x0b);
        var salt = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0a, 0x0b, 0x0c };
        var info = new byte[] { 0xf0, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8, 0xf9 };
        const string expectedOkm =
            "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf" +
            "34007208d5b887185865";

        var okm = Convert.ToHexString(HkdfKeyDeriver.Expand(
            HkdfKeyDeriver.Extract(ikm, salt),
            info,
            outputLength: 42)).ToLowerInvariant();

        Assert.Equal(expectedOkm, okm);
    }

    /// <summary>RFC 5869 A.3, Test Case 2 (SHA-256): entradas largas (80/80/80 bytes), 82 de salida
    /// — cubre el caso de MÁS de un bloque de Expand (encadenamiento T(i) con contador de byte).</summary>
    [Fact]
    public void ExtractExpand_Rfc5869TestCase2_MatchesOfficialOkm()
    {
        var ikm = new byte[80];
        Array.Fill(ikm, (byte)0x00);
        for (var index = 0; index < ikm.Length; index++)
        {
            ikm[index] = (byte)index;
        }

        var salt = new byte[80];
        for (var index = 0; index < salt.Length; index++)
        {
            salt[index] = (byte)(0x60 + index);
        }

        var info = new byte[80];
        for (var index = 0; index < info.Length; index++)
        {
            info[index] = (byte)(0xb0 + index);
        }

        const string expectedOkm =
            "b11e398dc80327a1c8e7f78c596a49344f012eda2d4efad8a050cc4c19afa97c" +
            "59045a99cac7827271cb41c65e590e09da3275600c2f09b8367793a9aca3db71" +
            "cc30c58179ec3e87c14c01d5c1f3434f1d87";

        var okm = Convert.ToHexString(HkdfKeyDeriver.Expand(
            HkdfKeyDeriver.Extract(ikm, salt),
            info,
            outputLength: 82)).ToLowerInvariant();

        Assert.Equal(expectedOkm, okm);
    }

    /// <summary>RFC 5869 A.4, Test Case 3 (SHA-256): salt e info VACÍOS — fija la semántica del
    /// "salt vacío explícito" (Extract usa HashLen ceros, RFC §2.2).</summary>
    [Fact]
    public void Extract_EmptySalt_UsesHashLengthZerosPerRfc()
    {
        var ikm = new byte[22];
        Array.Fill(ikm, (byte)0x0b);
        const string expectedOkm =
            "8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2" +
            "d9d201395faa4b61a96c8";

        var okm = Convert.ToHexString(HkdfKeyDeriver.Derive(ikm, info: default, outputLength: 42))
            .ToLowerInvariant();

        Assert.Equal(expectedOkm, okm);
    }

    /// <summary>Derive == Extract(default) + Expand (composición del helper público).</summary>
    [Fact]
    public void Derive_ComposesExtractWithDefaultSalt_AndExpand()
    {
        var ikm = new byte[32];
        Random.Shared.NextBytes(ikm);
        var info = Encoding.ASCII.GetBytes("etiqueta-de-prueba");

        var composed = Convert.ToHexString(HkdfKeyDeriver.Derive(ikm, info, 32));
        var manual = Convert.ToHexString(HkdfKeyDeriver.Expand(HkdfKeyDeriver.Extract(ikm, default), info, 32));

        Assert.Equal(manual, composed);
    }

    /// <summary>Expand rechaza una longitud mayor al máximo del RFC (255 × HashLen) y cero.</summary>
    [Fact]
    public void Expand_OutputLength_OutOfBounds_Throws()
    {
        var prk = new byte[32];
        Assert.Throws<ArgumentOutOfRangeException>(() => HkdfKeyDeriver.Expand(prk, default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => HkdfKeyDeriver.Expand(prk, default, HkdfKeyDeriver.MaxOutputLength + 1));
    }

    // ---------- KAT de las subclaves del sistema (vectores propios fijados) ----------

    /// <summary>
    /// Master key de prueba (base64 de 0x00..0x1f, 32 bytes). Los OKM esperados de las dos
    /// subclaves se calcularon con una implementación independiente de HKDF (RFC 5869, salt
    /// vacío explícito) y quedan petrificados: este es el KAT de las etiquetas de dominio de
    /// Fixedfy (H-01/S-13).
    /// </summary>
    private const string TestMasterKeyBase64 = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    private const string ExpectedTotpEncryptionSubKey =
        "fff0b24af25e169c3916bc2c4f485006092a19636cc73d40f968bab77b28468b";

    private const string ExpectedRecoveryMacSubKey =
        "6bfb3a3cbc6a60202984f2f2cf47cdb3df075704de431663c9f7aafb0bca8489";

    [Fact]
    public void TwoFactorKeyMaterial_SubKeys_MatchFixedKnownAnswerValues()
    {
        var material = new TwoFactorKeyMaterial(Options.Create(new TwoFactorKeyOptions
        {
            EncryptionKey = TestMasterKeyBase64,
        }));

        Assert.Equal(
            ExpectedTotpEncryptionSubKey,
            Convert.ToHexString(material.TotpEncryptionSubKey).ToLowerInvariant());
        Assert.Equal(
            ExpectedRecoveryMacSubKey,
            Convert.ToHexString(material.RecoveryMacSubKey).ToLowerInvariant());
    }

    /// <summary>Las subclaves son independientes (labels distintos ⇒ claves distintas, H-01) y
    /// deterministas (mismo master ⇒ mismas subclaves en cualquier instancia).</summary>
    [Fact]
    public void TwoFactorKeyMaterial_SubKeys_AreDistinctAndDeterministic()
    {
        var material = CreateMaterial();
        var other = CreateMaterial();

        Assert.Equal(material.TotpEncryptionSubKey, other.TotpEncryptionSubKey);
        Assert.Equal(material.RecoveryMacSubKey, other.RecoveryMacSubKey);
        Assert.NotEqual(material.TotpEncryptionSubKey, material.RecoveryMacSubKey);
        Assert.Equal(32, material.TotpEncryptionSubKey.Length);
        Assert.Equal(32, material.RecoveryMacSubKey.Length);
    }

    private static TwoFactorKeyMaterial CreateMaterial() => new(Options.Create(new TwoFactorKeyOptions
    {
        EncryptionKey = TestMasterKeyBase64,
    }));
}
