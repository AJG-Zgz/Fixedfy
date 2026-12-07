using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Resuelve la organización activa del usuario (spec 003). En 002 no existe membership todavía:
/// la implementación por defecto devuelve <see cref="Fixedfy.Domain.Identity.User.TenantId"/>.
/// </summary>
public interface IMembershipResolver
{
    Task<Guid?> ResolveTenantIdAsync(UserId userId, CancellationToken cancellationToken = default);
}
