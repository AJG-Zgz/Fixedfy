using System.Text;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Infrastructure.Identity.Cryptography;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Identity.Cryptography;

/// <summary>
/// Protector AES-256-GCM (spec 004, D5/H-02): round-trip, NO-determinismo (nonce aleatorio de
/// 12 B por operación — dos cifras del mismo texto jamás iguales), rechazo de cifras corruptas
/// y FAIL-FAST de la clave maestra ausente/corta/inválida (sin default, mensaje accionable).
/// </summary>
public sealed class AesGcmSecretProtectorTests
{
    /// <summary>Master key de prueba (la misma petrificada en HkdfKeyDeriverTests).</summary>
    private const string TestMasterKeyBase64 = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    private static AesGcmSecretProtector CreateProtector() => new(new TwoFactorKeyMaterial(
        Options.Create(new TwoFactorKeyOptions { EncryptionKey = TestMasterKeyBase64 })));

    // ---------- Round-trip ----------

    [Theory]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ")]
    [InlineData("texto con espacios y símbolos: !\"#$%&/()=?¡¿")]
    [InlineData("")]
    [InlineData("🤖 secreto-unicode-𓀀")]
    public void Protect_Unprotect_RoundTrips(string plaintext)
    {
        var protector = CreateProtector();

        var cipher = protector.Protect(plaintext);

        Assert.NotEqual(plaintext, cipher);
        Assert.Equal(plaintext, protector.Unprotect(cipher));
    }

    // ---------- No-determinismo (nonce aleatorio por operación, H-02) ----------

    /// <summary>Dos cifras del MISMO texto en claro nunca son iguales (nonce fresco de 12 B por
    /// operación); ambas descifran al original.</summary>
    [Fact]
    public void Protect_SamePlaintextTwice_ProducesDifferentCiphers()
    {
        var protector = CreateProtector();
        const string plaintext = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

        var first = protector.Protect(plaintext);
        var second = protector.Protect(plaintext);

        Assert.NotEqual(first, second);
        Assert.Equal(plaintext, protector.Unprotect(first));
        Assert.Equal(plaintext, protector.Unprotect(second));
    }

    /// <summary>Formato de la cifra: base64(nonce(12) || tag(16) || ciphertext(n)) — un texto de
    /// n bytes UTF-8 produce exactamente 28 + n bytes decodificados.</summary>
    [Fact]
    public void Protect_OutputFormat_IsBase64NonceTagCiphertext()
    {
        var protector = CreateProtector();
        var plaintext = Encoding.UTF8.GetBytes("ABCDEFGH"); // 8 bytes

        var cipher = Convert.FromBase64String(protector.Protect(Encoding.UTF8.GetString(plaintext)));

        Assert.Equal(AesGcmSecretProtector.NonceSizeBytes + AesGcmSecretProtector.TagSizeBytes + 8, cipher.Length);
    }

    // ---------- Rechazo de cifras corruptas/malformadas ----------

    [Fact]
    public void Unprotect_TamperedCiphertext_ThrowsCryptographic()
    {
        var protector = CreateProtector();
        var payload = Convert.FromBase64String(protector.Protect("secreto"));

        // Alteración del ÚLTIMO byte (ciphertext): el tag de autenticación GCM lo detecta.
        payload[^1] ^= 0xFF;
        var tampered = Convert.ToBase64String(payload);

        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => protector.Unprotect(tampered));
    }

    [Fact]
    public void Unprotect_TamperedTag_ThrowsCryptographic()
    {
        var protector = CreateProtector();
        var payload = Convert.FromBase64String(protector.Protect("secreto"));

        // Alteración del TAG (byte 12): mismo fallo de autenticación que alterar el ciphertext.
        payload[13] ^= 0xFF;
        var tampered = Convert.ToBase64String(payload);

        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => protector.Unprotect(tampered));
    }

    [Theory]
    [InlineData("no-es-base64")]
    [InlineData("c2hvcnQ=")] // demasiado corto (< 28 bytes)
    public void Unprotect_MalformedCipher_ThrowsCryptographic(string cipher)
    {
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => CreateProtector().Unprotect(cipher));
    }

    /// <summary>Un protector con OTRA clave maestra no descifra cifras de la original (el tag no
    /// valida): rotación de entorno ⇒ fallo explícito, nunca basura silenciosa.</summary>
    [Fact]
    public void Unprotect_CipherFromDifferentKey_ThrowsCryptographic()
    {
        var otherKey = Convert.ToBase64String(new byte[32]);
        var otherProtector = new AesGcmSecretProtector(new TwoFactorKeyMaterial(
            Options.Create(new TwoFactorKeyOptions { EncryptionKey = otherKey })));

        var cipher = CreateProtector().Protect("secreto");

        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => otherProtector.Unprotect(cipher));
    }

    // ---------- Fail-fast de la clave maestra (H-02: nunca default) ----------

    [Fact]
    public void KeyMaterial_MissingKey_FailsFastWithActionableMessage()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new TwoFactorKeyMaterial(
            Options.Create(new TwoFactorKeyOptions { EncryptionKey = null })));

        Assert.Contains("Identity:TwoFactor:EncryptionKey", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void KeyMaterial_BlankKey_FailsFast(string raw)
    {
        Assert.Throws<InvalidOperationException>(() => new TwoFactorKeyMaterial(
            Options.Create(new TwoFactorKeyOptions { EncryptionKey = raw })));
    }

    [Fact]
    public void KeyMaterial_ShortKey_FailsFast()
    {
        // 16 bytes (AES-128): la clave exige EXACTAMENTE 32 (AES-256).
        var shortKey = Convert.ToBase64String(new byte[16]);

        var exception = Assert.Throws<InvalidOperationException>(() => new TwoFactorKeyMaterial(
            Options.Create(new TwoFactorKeyOptions { EncryptionKey = shortKey })));

        Assert.Contains("32 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeyMaterial_InvalidBase64_FailsFast()
    {
        Assert.Throws<InvalidOperationException>(() => new TwoFactorKeyMaterial(
            Options.Create(new TwoFactorKeyOptions { EncryptionKey = "no-es-base64!!" })));
    }

    // ---------- Validador de opciones (IValidateOptions, registro de DI) ----------

    [Fact]
    public void OptionsValidator_MissingKey_Fails()
    {
        var validator = new TwoFactorKeyOptionsValidator("Development");

        var result = validator.Validate(null, new TwoFactorKeyOptions { EncryptionKey = null });

        Assert.True(result.Failed);
        Assert.Contains("Identity:TwoFactor:EncryptionKey", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionsValidator_ValidKey_Succeeds()
    {
        var validator = new TwoFactorKeyOptionsValidator("Development");

        var result = validator.Validate(null, new TwoFactorKeyOptions { EncryptionKey = TestMasterKeyBase64 });

        Assert.False(result.Failed);
    }

    /// <summary>BE-A-03 (AUD-01): en SANDBOX la clave SOLO-DEV del repo es válida (quickstart).</summary>
    [Fact]
    public void OptionsValidator_DevelopmentRepositoryKey_InSandbox_Succeeds()
    {
        var validator = new TwoFactorKeyOptionsValidator("Development");

        var result = validator.Validate(null, new TwoFactorKeyOptions { EncryptionKey = EncryptionKeyParser.DevelopmentRepositoryKey });

        Assert.False(result.Failed);
    }

    /// <summary>BE-A-03 (AUD-01): FUERA de sandbox la clave EXACTA del repo se RECHAZA con
    /// mensaje accionable aunque sea criptográficamente válida (fail-closed: entorno nulo o
    /// desconocido tampoco es sandbox).</summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData(null)]
    [InlineData("entorno-desconocido")]
    public void OptionsValidator_DevelopmentRepositoryKey_OutsideSandbox_Fails(string? environmentName)
    {
        var validator = new TwoFactorKeyOptionsValidator(environmentName);

        var result = validator.Validate(null, new TwoFactorKeyOptions { EncryptionKey = EncryptionKeyParser.DevelopmentRepositoryKey });

        Assert.True(result.Failed);
        Assert.Contains("no es válida fuera de sandbox", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>BE-A-03: la deny-list es del valor EXACTO del repo — otra clave válida de 32
    /// bytes fuera de sandbox sigue siendo legítima.</summary>
    [Fact]
    public void OptionsValidator_DistinctValidKey_OutsideSandbox_Succeeds()
    {
        var distinctKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(offset => (byte)(0x40 + offset)).ToArray());
        var validator = new TwoFactorKeyOptionsValidator("Production");

        var result = validator.Validate(null, new TwoFactorKeyOptions { EncryptionKey = distinctKey });

        Assert.False(result.Failed);
    }
}
