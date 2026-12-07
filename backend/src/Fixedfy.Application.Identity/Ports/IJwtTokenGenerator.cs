using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>Genera access tokens JWT firmados RS256.</summary>
public interface IJwtTokenGenerator
{
    /// <param name="userId">Sujeto (<c>sub</c>).</param>
    /// <param name="tenantId">Organización (<c>tenant_id</c>), derivada de la membership, nunca del cliente.</param>
    /// <param name="issuedAt">Instante de emisión (reloj inyectado).</param>
    AccessToken GenerateAccessToken(UserId userId, Guid tenantId, DateTimeOffset issuedAt);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);
