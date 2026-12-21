using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 007/T3 offline (SQLite sandbox, migración real): el resolvedor del pool de asignación
/// (<c>EfAgentPoolResolver</c>, D3/US-2) sobre las Memberships reales de 003. Cubre: el orden
/// determinista (antigüedad de membership <c>CreatedAt</c> asc con desempate <c>UserId</c>
/// ORDINAL — la rotación del round-robin debe ser estable y reproducible), el filtro del pool
/// del round-robin (SOLO Agents activos) y del pool extendido (Agents ∪ TenantAdmin activos;
/// Reporters/inactivos jamás), el fail-closed sin contexto de tenant y el aislamiento
/// cross-tenant (los ids de otra organización jamás aparecen: org ajena ⇒ vacío, sin oráculo).
/// </summary>
public sealed class AgentPoolResolverSqliteTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    // ---------- Orden determinista (D3) ----------

    /// <summary>Pool del round-robin: SOLO Agents activos, ordenados por antigüedad de
    /// membership; los dos agentes de CreatedAt idéntico se desempatan por UserId ordinal.</summary>
    [Fact]
    public async Task GetActiveAgents_OrdersBySeniority_WithUserIdOrdinalTiebreak()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantsAsync(fixture);

        await using var context = fixture.CreateContext(new FakeTenantContext(seed.TenantA));
        var resolver = new EfAgentPoolResolver(context);

        var pool = await resolver.GetActiveAgentsAsync(seed.TenantA);

        Assert.True(pool.IsSuccess);
        var expectedAgents = seed.AgentsOfA
            .OrderBy(agent => agent.CreatedAt)
            .ThenBy(agent => agent.UserId)
            .Select(agent => agent.UserId)
            .ToArray();
        Assert.Equal(expectedAgents, pool.Value.Select(actor => actor.Value).ToArray());
    }

    [Fact]
    public async Task GetAssignableUsers_IncludesTenantAdminsAndAgents()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantsAsync(fixture);

        await using var context = fixture.CreateContext(new FakeTenantContext(seed.TenantA));
        var resolver = new EfAgentPoolResolver(context);

        var pool = await resolver.GetAssignableUsersAsync(seed.TenantA);

        Assert.True(pool.IsSuccess);
        var expected = seed.AssignableOfA
            .OrderBy(member => member.CreatedAt)
            .ThenBy(member => member.UserId)
            .Select(member => member.UserId)
            .ToArray();
        Assert.Equal(expected, pool.Value.Select(actor => actor.Value).ToArray());
        // El Reporter NO es asignable (ni inactivo ni Invited).
        Assert.DoesNotContain(seed.ReporterId, pool.Value.Select(actor => actor.Value));
        Assert.DoesNotContain(seed.InvitedAgentId, pool.Value.Select(actor => actor.Value));
        Assert.DoesNotContain(seed.DeactivatedAgentId, pool.Value.Select(actor => actor.Value));
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    [Fact]
    public async Task Resolver_CrossTenantMemberships_NeverResolved()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantsAsync(fixture);

        await using var contextA = fixture.CreateContext(new FakeTenantContext(seed.TenantA));
        var resolverA = new EfAgentPoolResolver(contextA);

        // El pool de A solo contiene ids de A (los de B jamás aparecen).
        var agentsOfA = await resolverA.GetActiveAgentsAsync(seed.TenantA);
        Assert.All(agentsOfA.Value, actor => Assert.Contains(actor.Value, seed.AgentsOfA.Select(agent => agent.UserId)));

        // Preguntar por la org de B DESDE el contexto de A: vacío (sin oráculo).
        var crossTenant = await resolverA.GetActiveAgentsAsync(seed.TenantB);
        Assert.True(crossTenant.IsSuccess);
        Assert.Empty(crossTenant.Value);

        // Un id de B NO es asignable desde A (indistinguible de inexistente → mismo 422 del handler).
        var assignableOfA = await resolverA.GetAssignableUsersAsync(seed.TenantB);
        Assert.Empty(assignableOfA.Value);

        // El tenant propietario (SU contexto) sí resuelve su pool.
        await using var contextB = fixture.CreateContext(new FakeTenantContext(seed.TenantB));
        var poolOfB = await new EfAgentPoolResolver(contextB).GetActiveAgentsAsync(seed.TenantB);
        Assert.True(poolOfB.IsSuccess);
        var expectedOfB = seed.AgentsOfB
            .OrderBy(agent => agent.CreatedAt)
            .ThenBy(agent => agent.UserId)
            .Select(agent => agent.UserId)
            .ToArray();
        Assert.Equal(expectedOfB, poolOfB.Value.Select(actor => actor.Value).ToArray());
    }

    /// <summary>Fail-closed (AGENTS §15): con el contexto SIN tenant resuelto el filtro global
    /// pliega a cero filas — vacío, jamás «todas» las memberships.</summary>
    [Fact]
    public async Task Resolver_WithoutTenantContext_ReturnsEmptyPool()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedTenantsAsync(fixture);

        await using var context = fixture.CreateContext(NullTenantContext.Instance);
        var pool = await new EfAgentPoolResolver(context).GetActiveAgentsAsync(Guid.NewGuid());

        Assert.True(pool.IsSuccess);
        Assert.Empty(pool.Value);
    }

    [Fact]
    public async Task Resolver_TenantWithoutAgents_ReturnsEmptyResult()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedTenantsAsync(fixture);

        var orphanTenant = Guid.Parse("99999999-9999-9999-9999-999999999999");
        await using var context = fixture.CreateContext(new FakeTenantContext(orphanTenant));
        var pool = await new EfAgentPoolResolver(context).GetActiveAgentsAsync(orphanTenant);

        Assert.True(pool.IsSuccess);
        Assert.Empty(pool.Value);
    }

    // ---------- helpers ----------

    /// <summary>Miembro sembrado para las aserciones de orden: id del usuario + CreatedAt de su
    /// membership (la antigüedad D3).</summary>
    private sealed record SeededMember(Guid UserId, DateTimeOffset CreatedAt);

    private sealed record SeedResult(
        Guid TenantA,
        Guid TenantB,
        IReadOnlyList<SeededMember> AgentsOfA,
        IReadOnlyList<SeededMember> AssignableOfA,
        IReadOnlyList<SeededMember> AgentsOfB,
        Guid ReporterId,
        Guid InvitedAgentId,
        Guid DeactivatedAgentId);

    /// <summary>
    /// Siembra DOS organizaciones con memberships reales de 003 y antigüedades controladas:
    /// A — agent1 (t+0), admin (t+1), agent2 y agent3 (t+2, empate → desempate ordinal),
    /// reporter (t+3), invitedAgent (Invited, t+4), deactivatedAgent (t+5, desactivado);
    /// B — un agente propio.
    /// </summary>
    private static async Task<SeedResult> SeedTenantsAsync(LifecycleSqliteFixture fixture)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);
        var clockAt = (int minutes) => new TestClock(Base.AddMinutes(minutes));

        var agent1 = NewUser("agent1@fixedfy.test");
        var admin = NewUser("admin@fixedfy.test");
        var agent2 = NewUser("agent2@fixedfy.test");
        var agent3 = NewUser("agent3@fixedfy.test");
        var reporter = NewUser("reporter@fixedfy.test");
        var invited = NewUser("invited@fixedfy.test");
        var deactivated = NewUser("deactivated@fixedfy.test");
        var agentOfB = NewUser("agent-b@fixedfy.test");

        var organizationA = Organization.Provision(
            "Org A", $"org-a-{Guid.NewGuid():N}", null, clockAt(0)).Value;
        Assert.True(organizationA.AddMembership(agent1.Id, Role.Agent, MembershipStatus.Active, false, clockAt(0)).IsSuccess);
        Assert.True(organizationA.AddMembership(admin.Id, Role.TenantAdmin, MembershipStatus.Active, false, clockAt(1)).IsSuccess);
        Assert.True(organizationA.AddMembership(agent2.Id, Role.Agent, MembershipStatus.Active, false, clockAt(2)).IsSuccess);
        Assert.True(organizationA.AddMembership(agent3.Id, Role.Agent, MembershipStatus.Active, false, clockAt(2)).IsSuccess);
        Assert.True(organizationA.AddMembership(reporter.Id, Role.Reporter, MembershipStatus.Active, false, clockAt(3)).IsSuccess);
        Assert.True(organizationA.AddMembership(invited.Id, Role.Agent, MembershipStatus.Invited, false, clockAt(4)).IsSuccess);
        Assert.True(organizationA.AddMembership(deactivated.Id, Role.Agent, MembershipStatus.Active, false, clockAt(5)).IsSuccess);

        // Desactivación por la raíz (transición §6): el pool del round-robin NO lo incluye.
        var deactivatedMembership = organizationA.Memberships.Single(membership => membership.UserId.Value == deactivated.Id.Value);
        Assert.True(organizationA.SetStatus(deactivatedMembership.Id, MembershipStatus.Deactivated, clockAt(6)).IsSuccess);

        var organizationB = Organization.Provision(
            "Org B", $"org-b-{Guid.NewGuid():N}", null, clockAt(0)).Value;
        Assert.True(organizationB.AddMembership(agentOfB.Id, Role.Agent, MembershipStatus.Active, false, clockAt(7)).IsSuccess);

        seedContext.Users.AddRange(agent1, admin, agent2, agent3, reporter, invited, deactivated, agentOfB);
        seedContext.Organizations.AddRange(organizationA, organizationB);
        await seedContext.SaveChangesAsync();

        return new SeedResult(
            TenantA: organizationA.Id.Value,
            TenantB: organizationB.Id.Value,
            AgentsOfA:
            [
                new(agent1.Id.Value, Base.AddMinutes(0)),
                new(agent2.Id.Value, Base.AddMinutes(2)),
                new(agent3.Id.Value, Base.AddMinutes(2)),
            ],
            AssignableOfA:
            [
                new(agent1.Id.Value, Base.AddMinutes(0)),
                new(admin.Id.Value, Base.AddMinutes(1)),
                new(agent2.Id.Value, Base.AddMinutes(2)),
                new(agent3.Id.Value, Base.AddMinutes(2)),
            ],
            AgentsOfB: [new(agentOfB.Id.Value, Base.AddMinutes(7))],
            ReporterId: reporter.Id.Value,
            InvitedAgentId: invited.Id.Value,
            DeactivatedAgentId: deactivated.Id.Value);

        static User NewUser(string email) => User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            new TestClock(Base)).Value;
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
