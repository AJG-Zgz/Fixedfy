using System.Security.Cryptography;

namespace Fixedfy.Application.Identity.Security;

/// <summary>
/// Hash del token de challenge de login 2FA (spec 004, US-2/D6): SHA-256 en hexadecimal
/// minúscula, idéntico al patrón de <see cref="RefreshTokenSecret.Hash"/> (002). Delega en él:
/// es el mismo algoritmo sobre un valor opaco ya de alta entropía, por lo que NO requiere un
/// puerto (decisión documentada en la tarea BE-02; los generadores de material aleatorio sí son
/// puertos: <c>IChallengeTokenGenerator</c>/<c>ITotpSecretGenerator</c>).
/// </summary>
public static class ChallengeTokenHasher
{
    public static string Hash(string token) => RefreshTokenSecret.Hash(token);
}
