using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 007/T3 offline (SQLite sandbox, migración real): las lecturas de ROL EFECTIVO y
/// PERMISO del ciclo de vida (<c>EfTenantRoleReader</c>/<c>EfTenantPermissionReader</c>,
/// US-1/US-2/US-3, D2/D9), que REUSAN el resolver de permisos de 003
/// (<c>EfMembershipPermissionsResolver</c> — la fuente de verdad de la membership, sin
/// duplicar la consulta ni la matriz Rol→Permisos). Cubre: rol canónico por snapshot
/// (Reporter/Agent/TenantAdmin), fail-closed (sin membership, membership Invited/Deactivated,
/// organización INACTIVA, rol fuera del catálogo de 003, cross-tenant ⇒ null) y la delegación
/// del lector de permisos en <see cref="PermissionPolicy"/> (mismas decisiones que 003,
/// fail-closed ante permisos desconocidos).
/// </summary>
public sealed class TenantRolePermissionReadersSqliteTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    // ---------- Rol efectivo canónico (D2) ----------

    [Theory]
    [InlineData("Reporter", "Reporter")]
    [InlineData("Agent", "Agent")]
    [InlineData("TenantAdmin", "TenantAdmin")]
    public async Task GetEffectiveRole_ReturnsCanonicalRoleFromSnapshot(string role, string expected)
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedAsync(fixture);
        var reader = CreateRoleReader(fixture, seed.TenantA);

        var effective = await reader.GetEffectiveRoleAsync(seed.Roles[role], seed.TenantA);

        Assert.Equal(expected, effective);
    }

    // ---------- Fail-closed (AGENTS §15, contrato del puerto) ----------

    [Fact]
    public async Task GetEffectiveRole_FailClosed_WithoutMembershipOrInactiveStatus()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedAsync(fixture);
        var reader = CreateRoleReader(fixture, seed.TenantA);

        // Id sin membership en el tenant: null (sin perfil de autorización confiable).
        Assert.Null(await reader.GetEffectiveRoleAsync(Guid.NewGuid(), seed.TenantA));

        // Membership Invited: sin perfil completo (no es Active).
        Assert.Null(await reader.GetEffectiveRoleAsync(seed.InvitedUserId, seed.TenantA));

        // Membership Deactivated: la revocación corta de inmediato (sin caché, H12 de 003).
        Assert.Null(await reader.GetEffectiveRoleAsync(seed.DeactivatedUserId, seed.TenantA));

        // Cross-tenant: un usuario de B preguntado contra el tenant de A es un null idéntico.
        Assert.Null(await reader.GetEffectiveRoleAsync(seed.AdminOfBUserId, seed.TenantA));
    }

    /// <summary>Organización INACTIVA ⇒ null (el snapshot exige org activa). No existe camino de
    /// Domain para desactivar la organización, así que la fila se corrompe DIRECTAMENTE con
    /// DbCommand parametrizado agnóstico (patrón Pre004RawSchemaSeeder).</summary>
    [Fact]
    public async Task GetEffectiveRole_FailClosed_WhenOrganizationInactive()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedAsync(fixture);
        var reader = CreateRoleReader(fixture, seed.TenantA);

        Assert.Equal("Agent", await reader.GetEffectiveRoleAsync(seed.AgentUserId, seed.TenantA));

        await ExecuteRawAsync(fixture, """UPDATE "Organizations" SET "IsActive" = @IsActive WHERE "Id" = @Id""",
            ("@IsActive", false), ("@Id", seed.TenantA));

        Assert.Null(await reader.GetEffectiveRoleAsync(seed.AgentUserId, seed.TenantA));
    }

    /// <summary>Rol FUERA del catálogo canónico de 003 (dato corrupto) ⇒ null: jamás se deriva
    /// autorización de un valor no confiable (doc de <c>EfTenantRoleReader</c>).</summary>
    [Fact]
    public async Task GetEffectiveRole_FailClosed_WhenRoleOutsideCatalog()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedAsync(fixture);
        var reader = CreateRoleReader(fixture, seed.TenantA);

        await ExecuteRawAsync(fixture, """UPDATE "Memberships" SET "Role" = @Role WHERE "Id" = @Id""",
            ("@Role", "Owner"), ("@Id", seed.MembershipOfAgentId));

        Assert.Null(await reader.GetEffectiveRoleAsync(seed.AgentUserId, seed.TenantA));
    }

    // ---------- Lector de permisos: delegación en la política canónica (D9) ----------

    /// <summary>El lector replica EXACTAMENTE las decisiones de
    /// <see cref="PermissionPolicy"/>/<see cref="RolePermissions"/> de 003 (fuente única): el
    /// Agent tiene TODO Incident:* (CommentInternal incluido) y Report:View; el Reporter solo
    /// Create/View/Comment; el TenantAdmin todo el catálogo; lo desconocido se deniega.</summary>
    [Fact]
    public async Task HasPermissionAsync_ReplicasCanonicalPolicyDecisions()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedAsync(fixture);
        var reader = CreatePermissionReader(fixture, seed.TenantA);
        var readerOfB = CreatePermissionReader(fixture, seed.TenantB);

        // Reporter (activo).
        Assert.True(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.IncidentCreate));
        Assert.True(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.IncidentView));
        Assert.True(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.IncidentComment));
        Assert.False(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.IncidentCommentInternal));
        Assert.False(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.IncidentAssign));
        Assert.False(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.IncidentTransition));
        Assert.False(await reader.HasPermissionAsync(seed.ReporterUserId, seed.TenantA, Permissions.UserList));

        // Agent (activo): CommentInternal SÍ (D9) + Assign/Transition (US-1/US-2).
        Assert.True(await reader.HasPermissionAsync(seed.AgentUserId, seed.TenantA, Permissions.IncidentCommentInternal));
        Assert.True(await reader.HasPermissionAsync(seed.AgentUserId, seed.TenantA, Permissions.IncidentAssign));
        Assert.True(await reader.HasPermissionAsync(seed.AgentUserId, seed.TenantA, Permissions.IncidentTransition));
        Assert.True(await reader.HasPermissionAsync(seed.AgentUserId, seed.TenantA, Permissions.ReportView));
        Assert.False(await reader.HasPermissionAsync(seed.AgentUserId, seed.TenantA, Permissions.UserManage));

        // TenantAdmin (activo): todo el catálogo.
        Assert.True(await reader.HasPermissionAsync(seed.AdminUserId, seed.TenantA, Permissions.UserList));
        Assert.True(await reader.HasPermissionAsync(seed.AdminUserId, seed.TenantA, Permissions.TenantConfigure));

        // Fail-closed: permiso fuera del catálogo, actor sin membership y cross-tenant.
        Assert.False(await reader.HasPermissionAsync(seed.AgentUserId, seed.TenantA, "Incident:Delete"));
        Assert.False(await reader.HasPermissionAsync(Guid.NewGuid(), seed.TenantA, Permissions.IncidentCreate));
        Assert.False(await reader.HasPermissionAsync(seed.AdminOfBUserId, seed.TenantA, Permissions.IncidentView));

        // El dueño (SU tenant) sí resuelve.
        Assert.True(await readerOfB.HasPermissionAsync(seed.AdminOfBUserId, seed.TenantB, Permissions.UserList));
    }

    // ---------- helpers ----------

    /// <summary>El resolver de 003 respeta el filtro global de Memberships (enraizado en el
    /// tenant del CONTEXTO) — el lector se construye con el contexto del tenant de la petición
    /// (en producción el DbContext scoped llega con el tenant del JWT resuelto).</summary>
    private static EfTenantRoleReader CreateRoleReader(LifecycleSqliteFixture fixture, Guid tenant)
    {
        var context = fixture.CreateContext(new FakeTenantContext(tenant));
        var resolver = new EfMembershipPermissionsResolver(
            context, Options.Create(new TwoFactorOptions()));
        return new EfTenantRoleReader(resolver);
    }

    private static EfTenantPermissionReader CreatePermissionReader(LifecycleSqliteFixture fixture, Guid tenant)
    {
        var context = fixture.CreateContext(new FakeTenantContext(tenant));
        var resolver = new EfMembershipPermissionsResolver(
            context, Options.Create(new TwoFactorOptions()));
        return new EfTenantPermissionReader(resolver);
    }

    private static async Task ExecuteRawAsync(
        LifecycleSqliteFixture fixture,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var context = fixture.CreateContext(NullTenantContext.Instance);
        var connection = context.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        await command.ExecuteNonQueryAsync();
    }

    private sealed record SeedResult(
        Guid TenantA,
        Guid TenantB,
        Guid ReporterUserId,
        Guid AgentUserId,
        Guid AdminUserId,
        Guid InvitedUserId,
        Guid DeactivatedUserId,
        Guid AdminOfBUserId,
        Guid MembershipOfAgentId,
        IReadOnlyDictionary<string, Guid> Roles);

    /// <summary>Siembra DOS organizaciones con memberships reales de 003: en A — reporter, agent
    /// y admin activos, un Invited y un Deactivated (transición por la raíz); en B — un admin.
    /// El contexto de consulta de los lectores NO lleva tenant (el resolver acota por el
    /// parámetro del tenant autenticado; el filtro global de Memberships exige coincidencia
    /// con el contexto… por eso los lectores se crean con contexto resuelto al tenant DE LA
    /// PETICIÓN: ver CreateRoleReader — se construyen por prueba sobre un contexto limpio y
    /// cada llamada de test crea el suyo).</summary>
    private static async Task<SeedResult> SeedAsync(LifecycleSqliteFixture fixture)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);
        var clockAt = (int minutes) => new TestClock(Base.AddMinutes(minutes));

        var reporter = NewUser("reporter@fixedfy.test");
        var agent = NewUser("agent@fixedfy.test");
        var admin = NewUser("admin@fixedfy.test");
        var invited = NewUser("invited@fixedfy.test");
        var deactivated = NewUser("deactivated@fixedfy.test");
        var adminOfB = NewUser("admin-b@fixedfy.test");

        var organizationA = Organization.Provision(
            "Org A", $"org-a-{Guid.NewGuid():N}", null, clockAt(0)).Value;
        Assert.True(organizationA.AddMembership(reporter.Id, Role.Reporter, MembershipStatus.Active, false, clockAt(1)).IsSuccess);
        Assert.True(organizationA.AddMembership(agent.Id, Role.Agent, MembershipStatus.Active, false, clockAt(2)).IsSuccess);
        Assert.True(organizationA.AddMembership(admin.Id, Role.TenantAdmin, MembershipStatus.Active, false, clockAt(3)).IsSuccess);
        Assert.True(organizationA.AddMembership(invited.Id, Role.Agent, MembershipStatus.Invited, false, clockAt(4)).IsSuccess);
        Assert.True(organizationA.AddMembership(deactivated.Id, Role.Agent, MembershipStatus.Active, false, clockAt(5)).IsSuccess);

        var agentMembershipId = organizationA.Memberships
            .Single(membership => membership.UserId.Value == agent.Id.Value).Id;
        var deactivatedMembershipId = organizationA.Memberships
            .Single(membership => membership.UserId.Value == deactivated.Id.Value).Id;
        Assert.True(organizationA.SetStatus(deactivatedMembershipId, MembershipStatus.Deactivated, clockAt(6)).IsSuccess);

        var organizationB = Organization.Provision(
            "Org B", $"org-b-{Guid.NewGuid():N}", null, clockAt(0)).Value;
        Assert.True(organizationB.AddMembership(adminOfB.Id, Role.TenantAdmin, MembershipStatus.Active, false, clockAt(7)).IsSuccess);

        seedContext.Users.AddRange(reporter, agent, admin, invited, deactivated, adminOfB);
        seedContext.Organizations.AddRange(organizationA, organizationB);
        await seedContext.SaveChangesAsync();

        return new SeedResult(
            TenantA: organizationA.Id.Value,
            TenantB: organizationB.Id.Value,
            ReporterUserId: reporter.Id.Value,
            AgentUserId: agent.Id.Value,
            AdminUserId: admin.Id.Value,
            InvitedUserId: invited.Id.Value,
            DeactivatedUserId: deactivated.Id.Value,
            AdminOfBUserId: adminOfB.Id.Value,
            MembershipOfAgentId: agentMembershipId.Value,
            Roles: new Dictionary<string, Guid>
            {
                ["Reporter"] = reporter.Id.Value,
                ["Agent"] = agent.Id.Value,
                ["TenantAdmin"] = admin.Id.Value,
            });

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
