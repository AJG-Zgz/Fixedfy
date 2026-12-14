using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Almacén de candidatos/estados de retención (spec 004, US-7/US-8/H-10, exención H1):
/// criterio de candidatos (≥1 membership, TODAS desactivadas ≥ umbral, usuario inactivo y no
/// anonimizado), lecturas SIN filtro de tenant (el contexto de los tests NO tiene tenant — el
/// filtro global devolvería 0 filas) y carga TRACKED de la raíz con TODAS sus memberships para
/// mutar vía la raíz (H-08). Sin contenedores: SQLite (los dual-BD reales viven en T2/T6).
/// </summary>
/// <remarks>
/// Modelo vigente (F-01, spec 003): <c>UX_Memberships_UserId</c> es ÚNICA GLOBAL — un usuario
/// tiene como mucho UNA membership en todo el sistema, de modo que el criterio «TODAS las
/// memberships desactivadas» equivale hoy a «su membership desactivada»; la consulta del
/// almacén sigue siendo genérica (agrupación por usuario) para sobrevivir a un futuro
/// multi-membership. Además, toda organización del seed conserva SIEMPRE un admin activo
/// (invariante de último admin de la raíz: sin él ni siquiera se puede desactivar a un agente).
/// </remarks>
public sealed class RetentionCandidateStoreTests : IDisposable
{
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create();
    private readonly FixedTestClock _clock = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task GetCandidates_ReturnsOnlyFullyDeactivatedInactiveUsers()
    {
        var userIds = await SeedScenarioAsync();

        // Umbral: 90 días atrás (Retention:DeactivatedUsers:Days=90). Las desactivaciones del
        // seed están retrodatadas a 100 días ("old") y a 10 días ("recent").
        var cutoff = _clock.UtcNow.AddDays(-90);

        await using var db = _database.CreateContext();
        var store = new RetentionCandidateStore(db);

        var candidates = await store.GetCandidatesAsync(cutoff);

        Assert.Equal(
            new[] { userIds["deactivatedOld"] }.Order(),
            candidates.Select(candidate => candidate.UserId).Order());
    }

    /// <summary>Sin tenant en el contexto, el filtro global de Membership devolvería CERO filas
    /// (comportamiento CR-P1): este test solo pasa porque las consultas de plataforma están
    /// exentas (H1) — es el guardián del COMPORTAMIENTO; el del escáner vive en
    /// <c>IgnoreQueryFiltersConventionTests</c>.</summary>
    [Fact]
    public async Task GetCandidates_WorksWithoutTenantContext_ExemptedPlatformPath()
    {
        await SeedScenarioAsync();
        var cutoff = _clock.UtcNow.AddDays(-90);

        await using var db = _database.CreateContext(); // NullTenantContext
        var store = new RetentionCandidateStore(db);

        var candidates = await store.GetCandidatesAsync(cutoff);

        Assert.Single(candidates);
    }

    /// <summary>Lectura de estado fresca (S-03): estado/rol/nombre de organización y banderas
    /// correctos para una membership desactivada (incluye el nombre de la org para el export
    /// US-6). F-01: una membership por usuario, pero la consulta es genérica por usuario.</summary>
    [Fact]
    public async Task GetMembershipStates_ReturnsDeactivatedMembershipState()
    {
        var (organizationIds, userIds, membershipIds) = await SeedTwoOrganizationsAsync();

        await using var db = _database.CreateContext();
        var store = new RetentionCandidateStore(db);

        var states = await store.GetMembershipStatesAsync(userIds["deactivatedInB"]);

        var state = Assert.Single(states);
        Assert.Equal(organizationIds["orgB"], state.OrganizationId);
        Assert.Equal("Deactivated", state.Status);
        Assert.Equal("TenantAdmin", state.Role);
        Assert.Equal("Org B", state.OrganizationName);
        // La ORGANIZACIÓN no tiene (aún) camino de desactivación (raíz de 003): siempre activa;
        // lo que valida este test es el estado DE LA MEMBERSHIP, no el de la organización.
        Assert.True(state.OrganizationIsActive);
        Assert.NotNull(state.DeactivatedAt);
        Assert.NotNull(state.ActivatedAt);
        Assert.Equal(membershipIds["deactivatedInB"], state.MembershipId);
        Assert.NotEqual(userIds["deactivatedInB"], state.MembershipId);
    }

    [Fact]
    public async Task GetMembershipStates_ReturnsActiveMembershipState()
    {
        var (organizationIds, userIds, _) = await SeedTwoOrganizationsAsync();

        await using var db = _database.CreateContext();
        var store = new RetentionCandidateStore(db);

        var states = await store.GetMembershipStatesAsync(userIds["agentInA"]);

        var state = Assert.Single(states);
        Assert.Equal(organizationIds["orgA"], state.OrganizationId);
        Assert.Equal("Agent", state.Role);
        Assert.Equal("Active", state.Status);
        Assert.Equal("Org A", state.OrganizationName);
        Assert.True(state.OrganizationIsActive);
        Assert.Null(state.DeactivatedAt);
    }

    [Fact]
    public async Task GetMembershipStates_UnknownUser_ReturnsEmpty()
    {
        await using var db = _database.CreateContext();
        var store = new RetentionCandidateStore(db);

        var states = await store.GetMembershipStatesAsync(Guid.NewGuid());

        Assert.Empty(states);
    }

    /// <summary>H-08: la raíz se carga TRACKED con TODAS sus memberships (incluidas las de
    /// otros usuarios) para que el invariante de último admin evalúe el conjunto completo; con
    /// el filtro global y contexto nulo el Include devolvería 0 filas (hueco que la exención
    /// H1 elimina).</summary>
    [Fact]
    public async Task GetOrganizationForSystemMutations_ReturnsTrackedRootWithAllMemberships()
    {
        var (organizationIds, _, _) = await SeedTwoOrganizationsAsync();

        await using var db = _database.CreateContext(); // NullTenantContext
        var store = new RetentionCandidateStore(db);

        var organization = await store.GetOrganizationForSystemMutationsAsync(
            OrganizationId.From(organizationIds["orgA"]));

        Assert.NotNull(organization);
        Assert.Equal("Org A", organization!.Name);

        // TODAS las memberships de la org (fundador-admin + agente), tracked y mutables.
        Assert.Equal(2, organization.Memberships.Count);
        var state = db.Entry(organization).State;
        Assert.True(state is EntityState.Unchanged or EntityState.Modified, $"Estado inesperado: {state}");
        Assert.All(
            organization.Memberships,
            membership => Assert.NotEqual(EntityState.Detached, db.Entry(membership).State));
    }

    [Fact]
    public async Task GetOrganizationForSystemMutations_UnknownOrganization_ReturnsNull()
    {
        await using var db = _database.CreateContext();
        var store = new RetentionCandidateStore(db);

        var organization = await store.GetOrganizationForSystemMutationsAsync(OrganizationId.From(Guid.NewGuid()));

        Assert.Null(organization);
    }

    // ---------- helpers ----------

    /// <summary>
    /// Escenario del criterio de candidatos: UNA organización con un fundador-admin SIEMPRE
    /// activo (invariante de último admin) y un agente por caso. La membership DESACTIVADA es
    /// una transición legítima de la raíz (<c>SetStatus</c>, que fija
    /// <c>DeactivatedAt = now</c>); los instantes históricos y los estados que el dominio no
    /// permite fijar con el reloj de la prueba (retrodataje, <c>DeactivatedAt = NULL</c>
    /// pre-backfill S-04) se ajustan por el change tracker de EF — técnica estándar de seed.
    /// Usuarios:
    /// <list type="bullet">
    /// <item><c>deactivatedOld</c>: inactivo, desactivado hace 100 días ⇒ CANDIDATO.</item>
    /// <item><c>recentlyDeactivated</c>: inactivo, desactivado hace 10 días ⇒ no (umbral).</item>
    /// <item><c>active</c>: membership activa ⇒ no.</item>
    /// <item><c>anonymized</c>: ya anonimizado (raíz, placeholder canónico) ⇒ no (idempotencia).</item>
    /// <item><c>pendingBackfill</c>: inactivo con DeactivatedAt NULL (pre-S-04) ⇒ no.</item>
    /// <item><c>adminFounder</c>: activo SIEMPRE (necesario para las transiciones) ⇒ no.</item>
    /// </list>
    /// </summary>
    private async Task<Dictionary<string, Guid>> SeedScenarioAsync()
    {
        await using var db = _database.CreateContext();

        var adminFounder = CreateUser("founder@fixedfy.test");
        var organization = Organization.Provision("Org Retención", "org-retencion", adminFounder.Id, _clock).Value;

        var userIds = new Dictionary<string, Guid>();
        userIds["adminFounder"] = adminFounder.Id.Value;
        var users = new List<User> { adminFounder };

        User AddAgent(string name)
        {
            var user = CreateUser($"{name}@fixedfy.test");
            Assert.True(organization.AddMembership(user.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, _clock).IsSuccess);
            userIds[name] = user.Id.Value;
            users.Add(user);
            return user;
        }

        var deactivatedOld = AddAgent("deactivatedOld");
        var recentlyDeactivated = AddAgent("recentlyDeactivated");
        AddAgent("active");
        var anonymized = AddAgent("anonymized");
        var pendingBackfill = AddAgent("pendingBackfill");
        var deactivatedOldId = deactivatedOld.Id.Value;
        var recentlyDeactivatedId = recentlyDeactivated.Id.Value;
        var anonymizedId = anonymized.Id.Value;
        var pendingBackfillId = pendingBackfill.Id.Value;

        // Desactivaciones vía la raíz (transición legítima; el fundador-admin sigue activo).
        DeactivateViaRoot(organization, deactivatedOldId);
        DeactivateViaRoot(organization, recentlyDeactivatedId);
        DeactivateViaRoot(organization, anonymizedId);
        DeactivateViaRoot(organization, pendingBackfillId);

        // Retrodataje histórico por el change tracker (el dominio solo permite now).
        var oldMembership = organization.Memberships.Single(m => m.UserId.Value == deactivatedOldId);
        db.Entry(oldMembership).Property(nameof(Membership.DeactivatedAt)).CurrentValue = _clock.UtcNow.AddDays(-100);
        var recentMembership = organization.Memberships.Single(m => m.UserId.Value == recentlyDeactivatedId);
        db.Entry(recentMembership).Property(nameof(Membership.DeactivatedAt)).CurrentValue = _clock.UtcNow.AddDays(-10);

        db.Users.AddRange(users);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        // Usuarios INACTIVOS (el job solo procesa inactivos; "active" queda activo): mutación
        // sobre las instancias ya TRACKED por el seed (sin re-consultar con .Value, que no se
        // traduce sobre la clave convertida).
        deactivatedOld.Deactivate();
        recentlyDeactivated.Deactivate();
        pendingBackfill.Deactivate();

        // "anonymized": anonimización por la raíz (US-7/US-8: placeholder canónico + señuelo).
        var anonymize = anonymized.Anonymize(
            $"deleted-{anonymized.Id.Value:N}@anonymized.invalid",
            PasswordHash.CreateFromHash("unusable-señuelo"),
            _clock);
        Assert.True(anonymize.IsSuccess, $"Anonymize falló: {anonymize.Error.Code}");
        await db.SaveChangesAsync();

        // pendingBackfill: DeactivatedAt vuelve a NULL (fila pre-backfill S-04).
        var pendingMembership = organization.Memberships.Single(m => m.UserId.Value == pendingBackfillId);
        db.Entry(pendingMembership).Property(nameof(Membership.DeactivatedAt)).CurrentValue = null;
        await db.SaveChangesAsync();

        return userIds;
    }

    /// <summary>DOS organizaciones para probar lecturas por usuario y carga de raíz con el
    /// conjunto completo de memberships (F-01: cada usuario pertenece a UNA sola org).</summary>
    private async Task<(Dictionary<string, Guid> OrganizationIds, Dictionary<string, Guid> UserIds, Dictionary<string, Guid> MembershipIds)> SeedTwoOrganizationsAsync()
    {
        await using var db = _database.CreateContext();

        var founderA = CreateUser("founder-a@fixedfy.test");
        var agentInA = CreateUser("agent-a@fixedfy.test");
        var adminB = CreateUser("admin-b@fixedfy.test");
        var deactivatedInB = CreateUser("deactivated-b@fixedfy.test");

        var orgA = Organization.Provision("Org A", "org-a-ret", founderA.Id, _clock).Value;
        Assert.True(orgA.AddMembership(agentInA.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, _clock).IsSuccess);

        var orgB = Organization.Provision("Org B", "org-b-ret", null, _clock).Value;
        Assert.True(orgB.AddMembership(adminB.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, _clock).IsSuccess);
        Assert.True(orgB.AddMembership(deactivatedInB.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, _clock).IsSuccess);
        // Transición legítima: adminB permanece como único admin activo de B.
        var membershipB = orgB.Memberships.Single(m => m.UserId == deactivatedInB.Id);
        Assert.True(orgB.SetStatus(membershipB.Id, MembershipStatus.Deactivated, _clock).IsSuccess);

        db.Users.AddRange([founderA, agentInA, adminB, deactivatedInB]);
        db.Organizations.AddRange([orgA, orgB]);
        await db.SaveChangesAsync();

        return (
            new Dictionary<string, Guid> { ["orgA"] = orgA.Id.Value, ["orgB"] = orgB.Id.Value },
            new Dictionary<string, Guid>
            {
                ["agentInA"] = agentInA.Id.Value,
                ["deactivatedInB"] = deactivatedInB.Id.Value,
            },
            new Dictionary<string, Guid> { ["deactivatedInB"] = membershipB.Id.Value });
    }

    private User CreateUser(string email) => User.Create(
        Email.Create(email).Value,
        PasswordHash.CreateFromHash("hash"),
        _clock).Value;

    private static void DeactivateViaRoot(Organization organization, Guid userId)
    {
        var membership = organization.Memberships.Single(m => m.UserId.Value == userId);
        Assert.True(organization.SetStatus(membership.Id, MembershipStatus.Deactivated, new FixedTestClock(DateTimeOffset.UtcNow)).IsSuccess);
    }

    public void Dispose() => _database.Dispose();
}
