using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
    /// <summary>
    /// Contexto de SEMILLA para los soportes de tests de Api (patrón de plataforma H1, MISMO
    /// patrón del <see cref="DevSeedRunner"/> del producto): el seeding de soporte corre FUERA de
    /// cualquier request autenticado, sobre un contexto DI que no tiene tenant resuelto, y el
    /// criterio estrella D4 de spec 016 (<see cref="TenantWriteInterceptor"/>, hallazgo DB-002)
    /// rechaza por diseño toda escritura por organización sin tenant — el equivalente en
    /// escritura del <c>WHERE FALSE</c> de lectura. El seed construye su PROPIO contexto con el
    /// tenant de la organización que él mismo provisiona (id estable del llamador), de modo que
    /// sus filas pasan por el criterio D4 como escrituras del propio tenant — nunca un bypass
    /// silencioso: el contexto es exclusivo del bloque de siembra y su tenant coincide con la
    /// organización sembrada (el aislamiento del filtro de lectura queda intacto).
    /// </summary>
    public static FixedfyDbContext CreateSeedContext(IServiceProvider services, Guid tenantId)
    {
        var options = services.GetRequiredService<DbContextOptions<FixedfyDbContext>>();
        return new FixedfyDbContext(options, new SeedTenantContext(tenantId));
    }

    public static Task<Organization> EnsureTestTenantAsync(
        FixedfyDbContext db,
        Fixedfy.Domain.Abstractions.IDateTimeProvider clock)
        => EnsureOrganizationAsync(db, clock, DevSeedData.TenantId);

    /// <summary>
    /// Garantía idempotente de una organización con el id EXACTO que el llamador solicita
    /// (soportes dual-BD, DB-001): la migración <c>AddTenancySchema</c> ya no siembra ninguna
    /// organización, de modo que un tenant del test se provisiona AQUÍ con su id estable
    /// (<c>DevSeedData.TenantId</c> para el tenant canónico del seed) en lugar de asumir un
    /// backfill. Si el llamador añade memberships DESPUÉS, capturan el id estable (la raíz se
    /// fija sobre <c>Added</c> antes del alta), replicando la fila que insertaba la migración.
    /// </summary>
    public static async Task<Organization> EnsureOrganizationAsync(
        FixedfyDbContext db,
        Fixedfy.Domain.Abstractions.IDateTimeProvider clock,
        Guid organizationId)
    {
        var organization = await db.Organizations
            .Include(candidate => candidate.Memberships)
            .FirstOrDefaultAsync(candidate => candidate.Id == OrganizationId.From(organizationId));

        if (organization is not null)
        {
            return organization;
        }

        // El tenant canónico del seed dev conserva nombre/slug documentados; los tenants
        // ad-hoc de las baterías dual derivan el slug del propio id (único por BD efímera).
        var isSeedTenant = organizationId == DevSeedData.TenantId;
        organization = Organization.Provision(
            isSeedTenant ? DevSeedData.OrganizationName : "Seed Tenant",
            isSeedTenant ? DevSeedData.TenantSlug : $"tenant-{organizationId.ToString("N")[..8]}",
            null,
            clock).Value;
        db.Entry(organization).Property(candidate => candidate.Id).CurrentValue =
            OrganizationId.From(organizationId);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        return organization;
    }

    /// <summary><see cref="ITenantContext"/> del seed de soporte: resuelve SIEMPRE el tenant de
    /// la organización que el llamador siembra (id estable, jamás un valor del cliente).</summary>
    private sealed class SeedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
