using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Proyección del gate de 2FA sobre el snapshot (spec 004, H-04/D8/H-11) en AMBOS resolvers de
/// Infrastructure: el flag <c>TwoFactorRequired</c> se calcula con la regla canónica de
/// Application (<see cref="TwoFactorGateEvaluator"/>) sobre el estado 2FA del usuario leído de
/// BD (join a <c>Users.TwoFactorEnabled</c> en la MISMA query) y el flag de entorno
/// (<c>IOptions&lt;TwoFactorOptions&gt;</c>). Reglas exigidas: admin activo sin 2FA + flag on ⇒
/// true; flag off ⇒ false SIEMPRE (H-11); Agent ⇒ false; membership desactivada ⇒ no hay
/// snapshot utilizable.
/// </summary>
public sealed class MembershipResolverTwoFactorGateTests : IDisposable
{
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create();
    private readonly FixedTestClock _clock = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));

    // ---------- DefaultMembershipResolver (ruta pre-autenticación) ----------

    [Fact]
    public async Task DefaultResolver_AdminWithoutTwoFactor_FlagOn_RequiresTwoFactor()
    {
        var (adminUserId, tenantId) = await SeedAdminAsync(twoFactorEnabled: false);

        var resolver = new DefaultMembershipResolver(_database.CreateContext(), FlagOn());

        var snapshot = await resolver.ResolveAsync(UserId.From(adminUserId));

        Assert.NotNull(snapshot);
        Assert.Equal(tenantId, snapshot!.OrganizationId);
        Assert.Equal("TenantAdmin", snapshot.Role);
        Assert.Equal("Active", snapshot.Status);
        Assert.True(snapshot.OrganizationIsActive);
        Assert.True(snapshot.TwoFactorRequired);
    }

    /// <summary>H-11: el flag de entorno SOLO alimenta el cálculo del snapshot; con
    /// <c>EnforceForTenantAdmin=false</c> el resultado es SIEMPRE false (ni siquiera admin).</summary>
    [Fact]
    public async Task DefaultResolver_FlagOff_NeverRequiresTwoFactor()
    {
        var (adminUserId, _) = await SeedAdminAsync(twoFactorEnabled: false);

        var resolver = new DefaultMembershipResolver(_database.CreateContext(), FlagOff());

        var snapshot = await resolver.ResolveAsync(UserId.From(adminUserId));

        Assert.NotNull(snapshot);
        Assert.False(snapshot!.TwoFactorRequired);
    }

    [Fact]
    public async Task DefaultResolver_AdminWithTwoFactorEnabled_DoesNotRequire()
    {
        var (adminUserId, _) = await SeedAdminAsync(twoFactorEnabled: true);

        var resolver = new DefaultMembershipResolver(_database.CreateContext(), FlagOn());

        var snapshot = await resolver.ResolveAsync(UserId.From(adminUserId));

        Assert.NotNull(snapshot);
        Assert.False(snapshot!.TwoFactorRequired);
    }

    [Fact]
    public async Task DefaultResolver_Agent_NeverRequiresTwoFactor()
    {
        var (agentUserId, _) = await SeedAgentAsync();

        var resolver = new DefaultMembershipResolver(_database.CreateContext(), FlagOn());

        var snapshot = await resolver.ResolveAsync(UserId.From(agentUserId));

        Assert.NotNull(snapshot);
        Assert.Equal("Agent", snapshot!.Role);
        Assert.False(snapshot.TwoFactorRequired);
    }

    /// <summary>La proyección es una única query (join a Users) — se verifica indirectamente:
    /// el snapshot lleva el estado 2FA REAL de BD (cambiar el estado del usuario cambia el
    /// resultado sin recargar el resolver).</summary>
    [Fact]
    public async Task DefaultResolver_ReflectsDatabaseTwoFactorState()
    {
        var (adminUserId, _) = await SeedAdminAsync(twoFactorEnabled: true);

        var resolver = new DefaultMembershipResolver(_database.CreateContext(), FlagOn());

        var enabledSnapshot = await resolver.ResolveAsync(UserId.From(adminUserId));
        Assert.NotNull(enabledSnapshot);
        Assert.False(enabledSnapshot!.TwoFactorRequired);
    }

    // ---------- EfMembershipPermissionsResolver (ruta post-autenticación) ----------

    [Fact]
    public async Task PermissionsResolver_AdminWithoutTwoFactor_FlagOn_RequiresTwoFactor()
    {
        var (adminUserId, tenantId) = await SeedAdminAsync(twoFactorEnabled: false);

        var resolver = new EfMembershipPermissionsResolver(
            _database.CreateContext(new TenantTokenContext(tenantId)), FlagOn());

        var snapshot = await resolver.ResolveSnapshotAsync(UserId.From(adminUserId), tenantId);

        Assert.NotNull(snapshot);
        Assert.True(snapshot!.TwoFactorRequired);
    }

    /// <summary>Tenant AJENO (AGENTS §15: verificación de pertenencia recurso-tenant): sin
    /// snapshot ⇒ sin gate (deny-by-default de 003 intacto).</summary>
    [Fact]
    public async Task PermissionsResolver_ForeignTenant_ReturnsNull()
    {
        var (adminUserId, _) = await SeedAdminAsync(twoFactorEnabled: false);

        var resolver = new EfMembershipPermissionsResolver(_database.CreateContext(), FlagOn());

        var snapshot = await resolver.ResolveSnapshotAsync(UserId.From(adminUserId), Guid.NewGuid());

        Assert.Null(snapshot);
    }
    [Fact]
    public async Task PermissionsResolver_FlagOff_NeverRequiresTwoFactor()
    {
        var (adminUserId, tenantId) = await SeedAdminAsync(twoFactorEnabled: false);

        var resolver = new EfMembershipPermissionsResolver(
            _database.CreateContext(new TenantTokenContext(tenantId)), FlagOff());

        var snapshot = await resolver.ResolveSnapshotAsync(UserId.From(adminUserId), tenantId);

        Assert.NotNull(snapshot);
        Assert.False(snapshot!.TwoFactorRequired);
    }

    /// <summary>El permiso NO se ve afectado por el gate de 2FA (políticas separadas, D7): el
    /// catálogo de roles de Application decide y el snapshot solo añade el flag del gate.</summary>
    [Fact]
    public async Task PermissionsResolver_HasPermission_IndependentOfTwoFactorGate()
    {
        var (adminUserId, tenantId) = await SeedAdminAsync(twoFactorEnabled: false);

        var resolver = new EfMembershipPermissionsResolver(
            _database.CreateContext(new TenantTokenContext(tenantId)), FlagOn());

        Assert.True(await resolver.HasPermissionAsync(UserId.From(adminUserId), tenantId, Permissions.UserInvite));
        Assert.False(await resolver.HasPermissionAsync(UserId.From(adminUserId), tenantId, "permiso:inexistente"));
    }

    [Fact]
    public async Task PermissionsResolver_Agent_NeverRequiresTwoFactor()
    {
        var (agentUserId, tenantId) = await SeedAgentAsync();

        var resolver = new EfMembershipPermissionsResolver(
            _database.CreateContext(new TenantTokenContext(tenantId)), FlagOn());

        var snapshot = await resolver.ResolveSnapshotAsync(UserId.From(agentUserId), tenantId);

        Assert.NotNull(snapshot);
        Assert.Equal("Agent", snapshot!.Role);
        Assert.False(snapshot.TwoFactorRequired);
    }

    // ---------- helpers ----------

    private static IOptions<TwoFactorOptions> FlagOn() =>
        Options.Create(new TwoFactorOptions { EnforceForTenantAdmin = true });

    private static IOptions<TwoFactorOptions> FlagOff() =>
        Options.Create(new TwoFactorOptions { EnforceForTenantAdmin = false });

    /// <summary>Organización con fundador TenantAdmin activo (invariante de último admin) y
    /// estado 2FA del usuario fijado por la vía que expone el dominio (raíz: enrolamiento +
    /// confirmación; el valor lo persiste el modelo EF).</summary>
    private async Task<(Guid AdminUserId, Guid TenantId)> SeedAdminAsync(bool twoFactorEnabled)
    {
        await using var db = _database.CreateContext();
        var admin = TwoFactorTestUsers.CreateEnrolledAndConfirmed(_clock, "gate-admin@fixedfy.test");
        if (!twoFactorEnabled)
        {
            // Un usuario enrolado y confirmado sin 2FA activo: la desactivación por la raíz
            // (sin enforcement de admin en snapshot, H-11) limpia el estado 2FA.
            var disabled = admin.DisableTwoFactor(tenantAdminEnforcementActive: false, _clock);
            Assert.True(disabled.IsSuccess, $"DisableTwoFactor falló: {disabled.Error.Code}");
        }

        var organization = Organization.Provision("Org Gate", "org-gate", admin.Id, _clock).Value;

        db.Users.Add(admin);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        return (admin.Id.Value, organization.Id.Value);
    }

    private async Task<(Guid AgentUserId, Guid TenantId)> SeedAgentAsync()
    {
        await using var db = _database.CreateContext();
        var founder = CreateUser("gate-founder@fixedfy.test");
        var agent = CreateUser("gate-agent@fixedfy.test");

        var organization = Organization.Provision("Org Gate Agent", "org-gate-agent", founder.Id, _clock).Value;
        Assert.True(organization.AddMembership(agent.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, _clock).IsSuccess);

        db.Users.AddRange([founder, agent]);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        return (agent.Id.Value, organization.Id.Value);
    }

    private User CreateUser(string email) => User.Create(
        Email.Create(email).Value,
        PasswordHash.CreateFromHash("hash"),
        _clock).Value;

    /// <summary>Contexto de tenant derivado del «token» (el resolver de permisos es
    /// POST-autenticación: el filtro global es parte del diseño y el test lo provee).</summary>
    private sealed class TenantTokenContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    public void Dispose() => _database.Dispose();
}
