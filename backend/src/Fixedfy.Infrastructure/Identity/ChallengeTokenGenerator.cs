using System.Security.Cryptography;
using Fixedfy.Application.Identity.Ports;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Token de challenge de login 2FA (spec 004, US-2/D6/S-07): 32 bytes (256 bits ≥ 128) de
/// <c>RandomNumberGenerator</c> codificados en base64url SIN relleno. El valor persistido es
/// EXCLUSIVAMENTE su hash SHA-256 (lo calcula Application con <c>ChallengeTokenHasher</c>;
/// el mismo patrón que <c>RefreshTokenSecret</c> de 002) — el token en claro jamás toca BD ni
/// logs. JAMÁS se deriva de datos del usuario (S-07: opaco y aleatorio).
/// </summary>
public sealed class ChallengeTokenGenerator : IChallengeTokenGenerator
{
    /// <summary>32 bytes = 256 bits de entropía (S-07 exige ≥128).</summary>
    public const int TokenSizeBytes = 32;

    public string CreateToken()
    {
        // base64url sin relleno (RFC 4648 §5): seguro en URLs y headers, sin '=' final.
        var bytes = RandomNumberGenerator.GetBytes(TokenSizeBytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
