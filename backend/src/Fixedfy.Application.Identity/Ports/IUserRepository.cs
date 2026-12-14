using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Repositorio del agregado <see cref="User"/>. Ninguna implementación expone
/// <c>DbContext</c> a Application (AGENTS.md §2).
/// </summary>
public interface IUserRepository
{
    /// <summary>
    /// Busca por email normalizado. En 002 el email es único global (sin membership aún);
    /// es una búsqueda PRE-autenticación y por tanto no filtra por tenant.
    /// </summary>
    Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default);

    Task<User?> GetByIdAsync(UserId userId, CancellationToken cancellationToken = default);

    Task AddAsync(User user, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    // ------------------------------------------------------------------ Spec 004 (2FA): lecturas con estado
    //
    // Ambos métodos usan default interface methods para NO romper la compilación de las
    // implementaciones existentes (EfUserRepository y los fakes de tests son ficheros compartidos
    // con BE-03: NO se editan en BE-02). SON ENTREGA OBLIGATORIA de BE-03, ver remarks.

    /// <summary>
    /// Carga el usuario CON las colecciones de 2FA hidratadas (<c>TwoFactorChallenges</c> y
    /// <c>RecoveryCodes</c>, delete-orphan en DB-01). Obligatoria para todo flujo que MUTA las
    /// hijas del agregado (issue/consume de challenge, consumo de recovery code, desactivación y
    /// anonimización, que limpian las colecciones): con una carga sin Include, el
    /// <c>Clear()</c> del Domain no vería filas existentes y dejaría huérfanas en BD.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Default (compatibilidad)</b>: reenvía a <see cref="GetByIdAsync"/> SIN hidratar. Las
    /// implementaciones DEBEN sobrescribirlo con Include de ambas navegaciones (BE-03) y los
    /// tests de integración (BE-05) deben verificar la hidratación real; el default existe solo
    /// para que fakes/implementaciones antiguas compilen con semántica coherente.
    /// </para>
    /// </remarks>
    Task<User?> GetByIdWithTwoFactorStateAsync(UserId userId, CancellationToken cancellationToken = default)
        => GetByIdAsync(userId, cancellationToken);

    /// <summary>
    /// Localiza el usuario cuyo challenge activo tiene el hash de token indicado (verify US-2).
    /// El hash lo calculó Application con <c>ChallengeTokenHasher.Hash</c> (SHA-256 hex
    /// minúscula). La columna <c>TwoFactorChallenges.TokenHash</c> es unique (DB-01).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Default fail-closed</b>: devuelve <see langword="null"/> (todo verify responde 401
    /// uniforme) hasta que BE-03 implemente el lookup real (join por <c>TokenHash</c>, con la
    /// colección de challenges hidratada y SIN filtro de tenant: <c>User</c> no lleva filtro y el
    /// challenge es global al usuario). Devolver null jamás concede sesión.
    /// </para>
    /// </remarks>
    Task<User?> FindByChallengeTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Task.FromResult<User?>(null);
}
