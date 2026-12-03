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
}
