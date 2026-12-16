namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Token de challenge de login 2FA (spec 004, US-2/D6/S-07): opaco, aleatorio de 32 bytes
/// (≥128 bits, base64url) con <c>RandomNumberGenerator</c>, JAMÁS derivado de datos del usuario.
/// Application solo lo genera vía este puerto (la criptografía vive en BE-03) y persiste
/// EXCLUSIVAMENTE su hash SHA-256 (<c>ChallengeTokenHasher</c>, helper local — el SHA-256 de un
/// valor opaco ya de alta entropía no requiere puerto: mismo patrón que
/// <c>RefreshTokenSecret.Hash</c> de 002).
/// </summary>
public interface IChallengeTokenGenerator
{
    /// <summary>Token opaco de challenge, de un solo propósito y TTL corto (5 min).</summary>
    string CreateToken();
}
