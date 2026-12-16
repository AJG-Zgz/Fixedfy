namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// El guardado del agregado <see cref="Fixedfy.Domain.Identity.User"/> perdió una carrera de
/// escritura condicional (spec 004): <c>TwoFactorChallenge.FailedCount</c> es concurrency token
/// (H-06, DB-01) e <c>RecoveryCode.UsedAt</c> también (S-05, DB-01), de modo que dos verify
/// paralelos no pueden persistir ambos. Cada implementación del repositorio traduce su excepción
/// nativa (<c>DbUpdateConcurrencyException</c>) a esta (mismo patrón que
/// <see cref="RefreshTokenConcurrencyException"/>; la traducción es entrega de BE-03).
/// Application NO conoce EF Core (AGENTS §2).
/// </summary>
public sealed class UserConcurrencyException : Exception
{
    public UserConcurrencyException()
        : base("El estado del usuario (challenge/recovery code) fue modificado concurrentemente por otra operación.")
    {
    }

    public UserConcurrencyException(Exception innerException)
        : base("El estado del usuario (challenge/recovery code) fue modificado concurrentemente por otra operación.", innerException)
    {
    }
}
