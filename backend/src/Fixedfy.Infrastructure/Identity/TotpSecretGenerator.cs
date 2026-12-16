using System.Security.Cryptography;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure.Identity.Cryptography;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Generador del secreto TOTP (spec 004, US-1/D5): 160 bits de <c>RandomNumberGenerator</c>
/// codificados en Base32 RFC 4648 SIN relleno (32 caracteres — compatible con las apps
/// autenticadoras; el decodificador propio sí acepta relleno si un gestor externo lo añade).
/// </summary>
/// <remarks>
/// El flujo de setup de Application consume el secreto EN CLARO de este puerto para
/// devolverlo UNA VEZ (<c>BeginTwoFactorSetupCommand</c>: devuelve <c>{secret, otpauth-uri}</c>)
/// y lo CIFRA él mismo vía <see cref="ISecretProtector"/> antes de persistirlo
/// (<c>User.BeginTwoFactorEnrollment</c>) — coherente con lo que BE-02 cableó. El secreto
/// jamás se loguea ni se audita (H-14).
/// </remarks>
public sealed class TotpSecretGenerator : ITotpSecretGenerator
{
    /// <summary>160 bits (RFC 4226 §4: recomendación de secreto de 160 bits = 20 bytes).</summary>
    public const int SecretSizeBytes = 20;

    public string GenerateBase32Secret()
        => Base32.Encode(RandomNumberGenerator.GetBytes(SecretSizeBytes), pad: false);
}
