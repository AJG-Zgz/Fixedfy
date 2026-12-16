namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Códigos de recuperación (spec 004, D6/H-18): generación y hash HMAC-SHA256 con la subclave
/// <c>recovery-mac</c> derivada por HKDF de la clave maestra. Implementación en BE-03.
/// </summary>
/// <remarks>
/// <para>
/// Decisión de diseño (BE-02): un ÚNICO puerto con las dos operaciones en vez de dos interfaces,
/// porque la NORMALIZACIÓN del código (H-18: sin guion, minúsculas) debe ser idéntica entre la
/// generación y el hash de verificación — si vivieran en puertos distintos, dos implementaciones
/// divergentes romperían silenciosamente el consumo de códigos. El formato fijado es
/// <c>xxxxx-xxxxx</c> (A-Z0-9, 10 símbolos ≈ 50 bits).
/// </para>
/// <para>
/// El hash rápido (HMAC-SHA256, no Argon2id) es adecuado: los códigos son de alta entropía
/// aleatoria y la fuerza bruta se frena con rate-limit (10/15min) y el lock del challenge.
/// Application jamás persiste ni registra códigos en claro: los entrega UNA VEZ al cliente
/// (US-1/US-4) y guarda solo los hashes vía <c>User.ReplaceRecoveryCodes</c>.
/// </para>
/// </remarks>
public interface IRecoveryCodeGenerator
{
    /// <summary>Genera un bloque de <paramref name="count"/> códigos en claro y sus hashes (mismo orden).</summary>
    RecoveryCodeBlock Generate(int count);

    /// <summary>
    /// Hash de un código propuesto por el cliente, con la MISMA normalización usada en
    /// <see cref="Generate"/> (contrato: el hash de un código generado es estable para el consumo
    /// vía <c>User.ConsumeRecoveryCode</c>).
    /// </summary>
    string Hash(string plaintextCode);
}

/// <summary>Bloque de códigos: en claro (respuesta única al usuario) y hashes (persistencia).</summary>
public sealed record RecoveryCodeBlock(IReadOnlyList<string> PlaintextCodes, IReadOnlyList<string> Hashes);
