using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Cifra opaca del secreto TOTP (spec 004, §3, decisión D5/H-01). Domain SOLO la transporta:
/// el cifrado/descifrado AES-256-GCM vive en Infrastructure (puerto <c>ISecretProtector</c>,
/// clave de <c>Identity:TwoFactor:EncryptionKey</c>) y la verificación RFC 6238 en
/// Application/Infrastructure (puerto <c>ITotpVerifier</c>). Aquí no hay criptografía, Base32
/// ni conocimiento del formato de la cifra: es un string opaco no vacío.
/// </summary>
public sealed class TwoFactorSecret : ValueObject
{
    public string Value { get; }

    private TwoFactorSecret(string value) => Value = value;

    public static Result<TwoFactorSecret> Create(string cipher)
    {
        if (string.IsNullOrWhiteSpace(cipher))
            return Result.Failure<TwoFactorSecret>(new Error("TwoFactorSecret.Empty", "The encrypted two-factor secret cannot be empty"));

        return Result.Success(new TwoFactorSecret(cipher));
    }

    /// <summary>Nunca filtra la cifra (patrón de <c>PasswordHash</c>).</summary>
    public override string ToString() => "[PROTECTED]";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }
}
