using System.Security.Cryptography;
using System.Text;
using Fixedfy.Application.Identity.Ports;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Identity.Cryptography;

/// <summary>
/// Protección de secretos en reposo (spec 004, D5/H-02): AES-256-GCM con la subclave HKDF
/// <c>totp-encryption</c> derivada de la clave maestra externa. BCL pura
/// (<c>System.Security.Cryptography.AesGcm</c>, sin dependencias nuevas, AGENTS §9).
/// </summary>
/// <remarks>
/// <para>
/// <b>Formato de la cifra</b> (fijado y documentado): <c>base64(nonce(12) || tag(16) ||
/// ciphertext(n))</c> — nonce aleatorio de 12 bytes POR OPERACIÓN, tag de autenticación de 16
/// bytes (<c>new AesGcm(key, 16)</c>, ARCH-01/H-02) y el texto cifrado al final. Con nonce
/// aleatorio por operación, dos cifras del MISMO texto en claro nunca son iguales (propiedad
/// verificada por test de no-determinismo). La clave se deriva por HKDF
/// (<see cref="TwoFactorKeyMaterial.TotpEncryptionSubKey"/>), nunca se usa la maestra directa.
/// </para>
/// <para>
/// <b>Fallos</b>: una cifra corrupta o malformada lanza <see cref="CryptographicException"/>
/// (fallo explícito del contrato del puerto; Application decide la respuesta). La clave
/// inválida no llega aquí: <see cref="TwoFactorKeyMaterial"/> falla en construcción (H-02).
/// </para>
/// </remarks>
public sealed class AesGcmSecretProtector(TwoFactorKeyMaterial keyMaterial) : ISecretProtector
{
    /// <summary>Nonce de 12 bytes por operación (recomendación de la BCL para GCM).</summary>
    public const int NonceSizeBytes = 12;

    /// <summary>Tag de autenticación de 16 bytes (ARCH-01/H-02: <c>new AesGcm(key, 16)</c>).</summary>
    public const int TagSizeBytes = 16;

    private readonly byte[] _subKey = keyMaterial.TotpEncryptionSubKey;

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSizeBytes];

        using var aes = new AesGcm(_subKey, TagSizeBytes);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        // payload = nonce || tag || ciphertext (formato fijado en remarks).
        var payload = new byte[NonceSizeBytes + TagSizeBytes + ciphertext.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSizeBytes);
        ciphertext.CopyTo(payload, NonceSizeBytes + TagSizeBytes);

        return Convert.ToBase64String(payload);
    }

    public string Unprotect(string cipher)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cipher);

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(cipher);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("La cifra del secreto no es base64 válido.", exception);
        }

        if (payload.Length < NonceSizeBytes + TagSizeBytes)
        {
            throw new CryptographicException(
                $"La cifra del secreto es demasiado corta (mínimo {NonceSizeBytes + TagSizeBytes} bytes).");
        }

        var nonce = payload.AsSpan(0, NonceSizeBytes);
        var tag = payload.AsSpan(NonceSizeBytes, TagSizeBytes);
        var ciphertext = payload.AsSpan(NonceSizeBytes + TagSizeBytes);
        var plaintextBytes = new byte[ciphertext.Length];

        using var aes = new AesGcm(_subKey, TagSizeBytes);
        try
        {
            // Un tag incorrecto (cifra truncada/re-ensamblada/clave distinta) lanza
            // AuthenticationTagMismatchException (derivada de CryptographicException).
            aes.Decrypt(nonce, ciphertext, tag, plaintextBytes);
        }
        catch (CryptographicException exception)
        {
            throw new CryptographicException("La cifra del secreto es inválida o fue manipulada.", exception);
        }

        return Encoding.UTF8.GetString(plaintextBytes);
    }
}
