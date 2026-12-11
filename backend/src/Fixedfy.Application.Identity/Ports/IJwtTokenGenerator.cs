using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>Genera access tokens JWT firmados RS256.</summary>
public interface IJwtTokenGenerator
{
    /// <param name="userId">Sujeto (<c>sub</c>).</param>
    /// <param name="tenantId">Organización (<c>tenant_id</c>), derivada de la membership, nunca del cliente.</param>
    /// <param name="tenantSlug">
    /// Slug de la organización (claim <c>tenant_slug</c>, spec 003 H8): resuelto de la membership
    /// en BD EN LA EMISIÓN (login/refresh) desde el snapshot del resolver; el guard
    /// <c>X-Tenant-Slug</c> contrasta la cabecera contra este claim SIN lookup por petición (el
    /// slug es inmutable en esta spec; si una spec futura lo vuelve mutable, se reintroduce el
    /// lookup). Nunca se acepta un slug del cliente.
    /// </param>
    /// <param name="issuedAt">Instante de emisión (reloj inyectado).</param>
    AccessToken GenerateAccessToken(UserId userId, Guid tenantId, string tenantSlug, DateTimeOffset issuedAt);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);
