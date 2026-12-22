using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Estado de la carrera S-03 simulada (spec 004, BE-05): id del candidato y de su organización,
/// configurado por el test DESPUÉS de construir el factory (el seed ocurre más tarde). La
/// reactivación se dispara UNA única vez para que los ticks sucesivos no la repitan.
/// </summary>
public sealed class ReactivationRace
{
    public Guid UserId { get; private set; }

    public Guid OrganizationId { get; private set; }

    public bool Triggered { get; private set; }

    public void Configure(Guid userId, Guid organizationId)
    {
        UserId = userId;
        OrganizationId = organizationId;
    }

    public void MarkTriggered() => Triggered = true;
}

/// <summary>
/// Decorador de pruebas de <see cref="IRetentionCandidateStore"/> (spec 004, S-03, H-10):
/// tras la SELECCIÓN de candidatos (<c>GetCandidatesAsync</c>) reactiva la membership del
/// candidato en un CONTEXTO DISTINTO (otro scope de DI, otro <c>DbContext</c>) — exactamente la
/// ventana de la carrera job-vs-reactivación que el handler del tick debe detectar con su
/// re-lectura fresca dentro de la transacción y descartar al candidato.
/// </summary>
/// <remarks>
/// La reactivación usa la RUTA DE PRODUCTO (raíz <c>Organization.SetStatus</c> vía el almacén de
/// plataforma con su exención H1): es la misma mutación legítima que haría un Admin al
/// reactivar al usuario entre la selección del job y su commit. Los demás métodos pasan
/// through al almacén real sin tocar nada.
/// </remarks>
public sealed class ReactivationRaceStore(
    RetentionCandidateStore inner,
    IServiceScopeFactory scopeFactory,
    ReactivationRace race) : IRetentionCandidateStore
{
    public async Task<IReadOnlyList<RetentionCandidate>> GetCandidatesAsync(
        DateTimeOffset deactivatedOnOrBeforeUtc,
        CancellationToken cancellationToken = default)
    {
        var candidates = await inner.GetCandidatesAsync(deactivatedOnOrBeforeUtc, cancellationToken);

        if (candidates.Any(candidate => candidate.UserId == race.UserId) && !race.Triggered)
        {
            race.MarkTriggered();

            // OTRO contexto (scope nuevo): la mutación del "admin reactivador" se confirma antes
            // de que el handler del tick llegue a su re-lectura de estados (S-03).
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();
            // D4 (spec 016, DB-002): la mutación de plataforma del test corre fuera de request —
            // sin tenant en el contexto DI — así que usa su PROPIO contexto con el tenant de la
            // organización que muta (patrón del DevSeedRunner; ver
            // TestTenantSeed.CreateSeedContext). La reactivación Deactivated→Active es la MISMA
            // mutación legítima que haría un Admin con su tenant resuelto (ruta de producto: raíz
            // Organization.SetStatus vía el almacén de plataforma con su exención H1 de lectura).
            await using var dbContext = TestTenantSeed.CreateSeedContext(services, race.OrganizationId);
            var store = new RetentionCandidateStore(dbContext);

            var organization = await store.GetOrganizationForSystemMutationsAsync(
                OrganizationId.From(race.OrganizationId), cancellationToken);
            Assert.NotNull(organization);
            Assert.True(organization!.IsActive, "La organización del candidato debe estar activa");

            var membership = Assert.Single(
                organization.Memberships,
                candidate => candidate.UserId.Value == race.UserId);
            Assert.True(
                organization.SetStatus(membership.Id, MembershipStatus.Active, clock).IsSuccess,
                "La reactivación Deactivated→Active debe ser una transición válida de la raíz");
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return candidates;
    }

    public Task<IReadOnlyList<UserMembershipState>> GetMembershipStatesAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
        => inner.GetMembershipStatesAsync(userId, cancellationToken);

    public Task<Organization?> GetOrganizationForSystemMutationsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default)
        => inner.GetOrganizationForSystemMutationsAsync(organizationId, cancellationToken);
}
