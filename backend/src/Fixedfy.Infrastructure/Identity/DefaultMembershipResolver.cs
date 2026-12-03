using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Resolución de membership de 002: devuelve el <c>TenantId</c> del usuario. En spec 003 se
/// sustituye por la consulta de <c>Membership</c> activa sin cambiar el puerto (design §3).
/// </summary>
public sealed class DefaultMembershipResolver(FixedfyDbContext dbContext) : IMembershipResolver
{
    public async Task<Guid?> ResolveTenantIdAsync(UserId userId, CancellationToken cancellationToken = default)
    {
        var user = await dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        return user?.TenantId;
    }
}
