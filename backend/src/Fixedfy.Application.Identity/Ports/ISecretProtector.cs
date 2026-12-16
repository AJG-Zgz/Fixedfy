namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Protección de secretos en reposo (spec 004, D5/H-01/H-02): AES-256-GCM con clave externa
/// (<c>Identity:TwoFactor:EncryptionKey</c>, env/KeyVault; validada al arranque, sin default) y
/// subclaves HKDF (<c>totp-encryption</c>). NUNCA se implementa en Application: la criptografía
/// vive en Infrastructure (BE-03). Application solo cifra/descifra a través de este puerto.
/// </summary>
public interface ISecretProtector
{
    /// <summary>Cifra el texto en claro; el resultado es una cifra opaca (nonce+tag+ciphertext).</summary>
    string Protect(string plaintext);

    /// <summary>Descifra una cifra producida por <see cref="Protect"/>. Ante cifra corrupta, lanza (fallo explícito).</summary>
    string Unprotect(string cipher);
}
