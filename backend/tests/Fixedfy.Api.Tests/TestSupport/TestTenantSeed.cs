using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Garantía de la organización <c>test-tenant</c> para los hosts de prueba (DB-001, spec 017).
/// La migración <c>AddTenancySchema</c> YA NO siembra la organización del seed (su
/// <c>InsertData</c> se retiró: una BD fresh migrada llega con <c>Organizations</c> a cero filas),
/// de modo que los helpers de siembra de los tests de Api YA NO pueden asumir el backfill de la
/// migración y dependen de ESTE helper (el seed de desarrollo del producto vive exclusivamente en
/// <c>DevSeedRunner</c>, gateado por entorno; los hosts de prueba corren con
/// <c>Database:Seed=false</c>).
/// </summary>
/// <remarks>
/// El id estable <see cref="DevSeedData.TenantId"/> se conserva: se fija sobre la raíz Added
/// (detached, ANTES del alta — la membership captura OrganizationId al crearse), replicando
/// exactamente la fila que insertaba la migración. Idempotente: si la organización ya existe (p.
/// ej. siembra doble sobre la misma BD), se devuelve la tracked sin duplicar.
/// </remarks>
public static class TestTenantSeed
{
    public static async Task<Organization> EnsureTestTenantAsync(
        FixedfyDbContext db,
        Fixedfy.Domain.Abstractions.IDateTimeProvider clock)
    {
        var organization = await db.Organizations
            .Include(candidate => candidate.Memberships)
            .FirstOrDefaultAsync(candidate => candidate.Id == OrganizationId.From(DevSeedData.TenantId));

        if (organization is not null)
        {
            return organization;
        }

        organization = Organization.Provision(
            DevSeedData.OrganizationName,
            DevSeedData.TenantSlug,
            null,
            clock).Value;
        db.Entry(organization).Property(candidate => candidate.Id).CurrentValue =
            OrganizationId.From(DevSeedData.TenantId);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        return organization;
    }
}
