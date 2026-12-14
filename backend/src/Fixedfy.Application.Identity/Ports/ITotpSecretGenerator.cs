namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Generación del secreto TOTP (spec 004, US-1/D5): Base32 RFC 4648 de 160 bits, entropía de
/// <c>RandomNumberGenerator</c>. Separado de <see cref="ITotpVerifier"/> por ISP: quien solo
/// verifica códigos (verify) no necesita generar secretos. Implementación en BE-03 (Base32).
/// </summary>
public interface ITotpSecretGenerator
{
    /// <summary>Secreto Base32 fresco (160 bits = 32 caracteres Base32 sin relleno).</summary>
    string GenerateBase32Secret();
}
