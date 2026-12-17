using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Directorio de usuarios del tenant en SOLO LECTURA (spec 006, D8; implementa el puerto exacto
/// <see cref="IUserDirectory"/>). Consulta los <c>Users</c> del esquema de tenancy SIEMPRE a
/// través de la membership en la organización solicitada (ISP del puerto: Ticketing no
/// referencia a Identity, AGENTS §3).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §15)</b>: el filtro global de <c>Membership</c> (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) es la primera barrera y el parámetro
/// <paramref name="organizationId"/> la segunda — un email de un usuario de otro tenant es
/// indistinguible de uno inexistente (ambos <see langword="null"/>, sin oráculo). El email de
/// un usuario SIN membership en el tenant jamás se resuelve (el vínculo con el tenant ES la
/// membership; D8 dato interno). La anonimización RGPD (004) ya sustituye el email por
/// placeholder: el resultado es el dato vigente del usuario.
/// </para>
/// </remarks>
public sealed class EfUserDirectory(FixedfyDbContext dbContext) : IUserDirectory
{
    public async Task<string?> GetEmailAsync(Guid userId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        // Membership del usuario EN la organización (cualquier estado: atribución histórica,
        // ver <c>EfIncidentReadEnricher</c>) × Users. Join por id: patrón probado de 003.
        var email = await dbContext.Memberships
            .Where(membership => (Guid)membership.OrganizationId == organizationId
                && (Guid)membership.UserId == userId)
            .Join(
                dbContext.Users,
                membership => membership.UserId,
                user => user.Id,
                (membership, user) => user.Email.Value)
            .FirstOrDefaultAsync(cancellationToken);

        return email;
    }
}
