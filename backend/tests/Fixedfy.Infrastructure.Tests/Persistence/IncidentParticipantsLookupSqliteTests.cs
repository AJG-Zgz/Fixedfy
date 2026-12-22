using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 009/T2 offline (SQLite con la MIGRACIÓN REAL): el lookup de participantes
/// <see cref="EfIncidentParticipantsLookup"/> (puerto <c>IIncidentParticipantsLookup</c>, D2 de
/// la spec 009). Devuelve creador/asignado/reference del incidente PROPIO del tenant;
/// ajena/inexistente/purgada → <see langword="null"/> (uniforme, sin oráculo cross-tenant) y
/// read-only (sin efecto sobre el change tracker).
/// </summary>
public sealed class IncidentParticipantsLookupSqliteTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Lookup_OwnIncident_ReturnsCreatorAssigneeAndReference()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, creatorId, assigneeId) = await SeedIncidentAsync(fixture, TenantA, withAssignee: true);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var participants = await new EfIncidentParticipantsLookup(context)
            .GetCreatorAndAssigneeAsync(TenantA, incidentId);

        Assert.NotNull(participants);
        Assert.Equal(creatorId, participants!.CreatorUserId);
        Assert.Equal(assigneeId, participants.AssigneeUserId);
        Assert.Equal("INC-000001", participants.Reference);
    }

    [Fact]
    public async Task Lookup_WithoutAssignee_ReturnsNullAssignee()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, creatorId, assigneeId) = await SeedIncidentAsync(fixture, TenantA, withAssignee: false);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        var participants = await new EfIncidentParticipantsLookup(context)
            .GetCreatorAndAssigneeAsync(TenantA, incidentId);

        Assert.NotNull(participants);
        Assert.Equal(creatorId, participants!.CreatorUserId);
        Assert.Null(participants.AssigneeUserId);
        Assert.Equal("INC-000001", participants.Reference);
    }

    [Fact]
    public async Task Lookup_CrossTenantOrUnknown_ReturnsNull_WithoutOracle()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentIdOfA, _, _) = await SeedIncidentAsync(fixture, TenantA, withAssignee: true);

        // El lookup con la organización de B sobre la incidencia de A: null uniforme (el filtro
        // global es la primera barrera y el parámetro la segunda — JAMÁS IgnoreQueryFilters).
        await using var contextB = fixture.CreateContext(new FixedTenantContext(TenantB));
        Assert.Null(await new EfIncidentParticipantsLookup(contextB)
            .GetCreatorAndAssigneeAsync(TenantB, incidentIdOfA));

        // Inexistente.
        await using var contextA = fixture.CreateContext(new FixedTenantContext(TenantA));
        Assert.Null(await new EfIncidentParticipantsLookup(contextA)
            .GetCreatorAndAssigneeAsync(TenantA, Guid.NewGuid()));
    }

    [Fact]
    public async Task Lookup_IsReadOnly_NoChangeTrackerSideEffects()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, _, _) = await SeedIncidentAsync(fixture, TenantA, withAssignee: true);

        await using var context = fixture.CreateContext(new FixedTenantContext(TenantA));
        await new EfIncidentParticipantsLookup(context).GetCreatorAndAssigneeAsync(TenantA, incidentId);

        // Read-only: el commit de la notificación es el UoW del handler consumidor.
        Assert.Empty(context.ChangeTracker.Entries());
    }

    private static async Task<(Guid IncidentId, Guid CreatorId, Guid? AssigneeId)> SeedIncidentAsync(
        LifecycleSqliteFixture fixture, Guid tenant, bool withAssignee)
    {
        await using var seedContext = fixture.CreateContext(new FixedTenantContext(tenant));
        var clock = new FixedTestClock(Base);

        var organization = Organization.Provision(
            "Org Participantes", $"org-lookup-{Guid.NewGuid():N}", null, clock).Value;

        var reporter = User.Create(
            Email.Create($"reporter-{Guid.NewGuid():N}@fixedfy.test").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;
        Assert.True(organization.AddMembership(
            reporter.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        seedContext.Users.Add(reporter);
        seedContext.Organizations.Add(organization);

        var incident = Fixedfy.Domain.Ticketing.Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(reporter.Id.Value),
            clock).Value;

        Guid? assigneeId = null;
        if (withAssignee)
        {
            var agent = User.Create(
                Email.Create($"agent-{Guid.NewGuid():N}@fixedfy.test").Value,
                PasswordHash.CreateFromHash("hash"),
                clock).Value;
            seedContext.Users.Add(agent);
            assigneeId = agent.Id.Value;
            Assert.True(incident.Assign(
                ActorId.From(agent.Id.Value),
                ActorId.From(reporter.Id.Value),
                clock).IsSuccess);
        }

        await seedContext.Incidents.AddAsync(incident);
        await seedContext.SaveChangesAsync();

        return (incident.Id.Value, reporter.Id.Value, assigneeId);
    }

    private sealed class FixedTenantContext(Guid tenantId) : Fixedfy.Application.Ports.ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
