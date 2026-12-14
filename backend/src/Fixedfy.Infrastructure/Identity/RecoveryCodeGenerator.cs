using System.Security.Cryptography;
using System.Text;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure.Identity.Cryptography;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Códigos de recuperación (spec 004, D6/H-18): 10 códigos (en MVP) con formato
/// <c>xxxxx-xxxxx</c> (A-Z0-9, 10 símbolos ≈ log2(36¹⁰) ≈ 50 bits de entropía) generados con
/// <c>RandomNumberGenerator</c>, y hash HMAC-SHA256 con la subclave <c>recovery-mac</c>
/// (HKDF de la clave maestra, SEC-01/S-13) — hash rápido adecuado para material de alta
/// entropía (decisión D6 del plan).
/// </summary>
/// <remarks>
/// <para>
/// <b>H-18 (normalización idéntica)</b>: la normalización (trim, sin guion, minúsculas) vive en
/// UN ÚNICO método privado usado tanto por <see cref="Generate"/> como por <see cref="Hash"/>,
/// de modo que el hash de verificación de un código generado SIEMPRE coincide con el hash
/// persistido (<c>User.ConsumeRecoveryCode</c>). El hash es hexadecimal minúscula (64 chars,
/// dentro de la columna <c>RecoveryCodes.Hash</c> de 128, DB-01).
/// </para>
/// <para>
/// Los códigos en claro se entregan UNA VEZ al cliente (US-1/US-4) y jamás se persisten,
/// loguean ni auditan; solo los hashes van a BD vía <c>User.ReplaceRecoveryCodes</c>.
/// </para>
/// </remarks>
public sealed class RecoveryCodeGenerator(TwoFactorKeyMaterial keyMaterial) : IRecoveryCodeGenerator
{
    /// <summary>Alfabeto del código: A-Z0-9 (36 símbolos ≈ 5.17 bits/símbolo).</summary>
    public const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    /// <summary>Símbolos por código (10 → ≈50 bits, H-18).</summary>
    public const int CodeSymbolCount = 10;

    /// <summary>Símbolos por grupo antes del guion (formato fijado <c>xxxxx-xxxxx</c>).</summary>
    public const int GroupSize = 5;

    private const char GroupSeparator = '-';

    /// <summary>Subclave de MAC <c>recovery-mac</c> (HKDF, S-13) derivada una vez por instancia.</summary>
    private readonly byte[] _macSubKey = keyMaterial.RecoveryMacSubKey;

    public RecoveryCodeBlock Generate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var plaintexts = new string[count];
        var hashes = new string[count];
        for (var index = 0; index < count; index++)
        {
            // Muestreo uniforme sin sesgo módulo (GetItems rechaza por rechazo-repetición).
            var symbols = RandomNumberGenerator.GetItems<char>(Alphabet, CodeSymbolCount);
            var symbolsText = new string(symbols);
            var plaintext = string.Create(CodeSymbolCount + 1, symbolsText, (span, text) =>
            {
                text[..GroupSize].CopyTo(span);
                span[GroupSize] = GroupSeparator;
                text[GroupSize..].CopyTo(span[(GroupSize + 1)..]);
            });

            plaintexts[index] = plaintext;
            hashes[index] = HashNormalized(Normalize(plaintext));
        }

        return new RecoveryCodeBlock(plaintexts, hashes);
    }

    public string Hash(string plaintextCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextCode);
        return HashNormalized(Normalize(plaintextCode));
    }

    /// <summary>
    /// H-18: NORMALIZACIÓN ÚNICA compartida por Generate y Hash (sin guion, minúsculas, trim).
    /// </summary>
    private static string Normalize(string code)
        => code.Trim().Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>HMAC-SHA256 con la subclave <c>recovery-mac</c>, hexadecimal minúscula.</summary>
    private string HashNormalized(string normalized)
        => Convert.ToHexString(HMACSHA256.HashData(_macSubKey, Encoding.UTF8.GetBytes(normalized)))
            .ToLowerInvariant();
}
