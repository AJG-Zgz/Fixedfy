using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Configurations;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Criterio estrella D4 (spec 016; hallazgo DB-002/BE-201): tests UNITARIOS del
/// <see cref="TenantWriteInterceptor"/> contra SQLite (motor sandbox, AGENTS §4). El interceptor
/// se registra en las opciones de cada contexto (mismo mecanismo que la composición DI). Cubre:
/// Added/Modified cross-tenant rechazados SIN persistir nada, escritura con propiedad SHADOW de
/// tenant rechazada, contexto SIN tenant → rechazo SIEMPRE (salvo la allowlist explícita de
/// bootstrap), contrato de auditoría 002 y el camino correcto que persiste.
/// </summary>
public sealed class TenantWriteInterceptorSqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Actor = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>Reloj sin estado de producción (patrón de 005: instancia nueva, sin DI en el test).</summary>
    private static readonly SystemDateTimeProvider Clock = new();

    // ---------- Added cross-tenant (US-2) ----------

    [Fact]
    public async Task Added_CrossTenantEntity_IsRejected_WithoutPersistingAnything()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        // El caller estampa la organización AJENA (B) sobre una escritura del contexto de A.
        var foreign = CreateIncident(TenantB, "INC-000001", "Incidencia de otro tenant");
        context.Incidents.Add(foreign);

        await Assert.ThrowsAsync<TenantWriteViolationException>(() => context.SaveChangesAsync());

        // Fail-closed: NADA se persistió (el SaveChanges completo se rechazó).
        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantB));
        Assert.Equal(0, await verify.Incidents.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Modified cross-tenant (US-2) ----------

    [Fact]
    public async Task Modified_CrossTenantEntity_IsRejected_WithoutPersistingAnything()
    {
        await using var fixture = InterceptorSqliteFixture.Create();

        // Semilla legítima del tenant B (su propio contexto: B == B pasa el criterio).
        Guid incidentBId;
        await using (var contextB = fixture.CreateContext(new FakeTenantContext(TenantB)))
        {
            var incident = CreateIncident(TenantB, "INC-000001", "Título original de B");
            await new EfIncidentRepository(contextB).AddAsync(incident);
            await new EfIncidentRepository(contextB).SaveChangesAsync();
            incidentBId = incident.Id.Value;
        }

        // El contexto de A carga la fila de B (exención H1 de lectura EN UN TEST) y la muta: el
        // guardado intentaría reescribir una fila cross-tenant → el interceptor la rechaza.
        await using (var contextA = fixture.CreateContext(new FakeTenantContext(TenantA)))
        {
            var foreign = await contextA.Incidents.IgnoreQueryFilters().SingleAsync();
            contextA.Entry(foreign).Property(nameof(Incident.Title)).CurrentValue =
                IncidentTitle.Create("Título mutado cross-tenant").Value;

            await Assert.ThrowsAsync<TenantWriteViolationException>(() => contextA.SaveChangesAsync());
        }

        // El estado persistido de B queda INTACTO (nada se escribió).
        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantB));
        var loaded = await verify.Incidents.SingleAsync();
        Assert.Equal("Título original de B", loaded.Title.Value);
    }

    // ---------- Propiedad SHADOW de tenant (hijas de la raíz) ----------

    [Fact]
    public async Task Added_WithShadowTenantProperty_CrossTenant_IsRejected()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        // La hija (sin propiedad CLR) llega con su shadow de tenant estampada MALICIOSAMENTE con
        // la organización ajena: el criterio D4 la alcanza igual (real o shadow).
        var incident = CreateIncident(TenantA, "INC-000001", "Incidencia propia");
        var comment = incident.AddComment(ActorId.From(Actor), "Comentario estampado al tenant ajeno", false, Clock).Value;

        var added = context.IncidentComments.Add(comment);
        added.Property("IncidentId").CurrentValue = incident.Id.Value;
        added.Property(TenantModelConvention.OrganizationIdPropertyName).CurrentValue = TenantB;
        await Assert.ThrowsAsync<TenantWriteViolationException>(() => context.SaveChangesAsync());

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(0, await verify.IncidentComments.CountAsync());
    }

    /// <summary>El estampado CORRECTO (pipeline compartido, sombras desde la raíz propietaria)
    /// persiste y la fila es del propio tenant — control del camino válido.</summary>
    [Fact]
    public async Task Added_WithShadowTenantProperty_FromOwnerRoot_IsAccepted()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);

        var incident = CreateIncident(TenantA, "INC-000001", "Incidencia propia");
        incident.AddComment(ActorId.From(Actor), "Comentario legítimo de la raíz", false, Clock);

        await repository.AddAsync(incident);
        await repository.SaveChangesAsync(); // → TicketingSavePipeline: estampado + interceptor

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        var comment = await verify.IncidentComments.SingleAsync();
        Assert.Equal(
            TenantA,
            verify.Entry(comment).Property(TenantModelConvention.OrganizationIdPropertyName).CurrentValue);
    }

    // ---------- Contexto SIN tenant (equivalente en escritura al WHERE FALSE de lectura) ----------

    [Fact]
    public async Task WithoutTenantContext_AnyAddedWrite_IsRejected()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(null));

        context.Incidents.Add(CreateIncident(TenantA, "INC-000001", "Incidencia sin contexto"));

        await Assert.ThrowsAsync<TenantWriteViolationException>(() => context.SaveChangesAsync());

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(0, await verify.Incidents.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>Allowlist H1 (bootstrap): organización NUEVA + su membership fundadora en el
    /// MISMO lote sin contexto de tenant (provisioning anónimo de 003 / seed) es la ÚNICA
    /// escritura por organización admitida sin tenant.</summary>
    [Fact]
    public async Task WithoutTenantContext_BootstrapOrganizationWithFounderMembership_IsAccepted()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(null));

        var user = User.Create(
            Email.Create("founder@fixedfy.test").Value,
            PasswordHash.CreateFromHash("hash"),
            Clock).Value;
        var organization = Organization.Provision("Org Bootstrap", "org-bootstrap", user.Id, Clock).Value;

        context.Users.Add(user);
        context.Organizations.Add(organization);
        await context.SaveChangesAsync(); // la membership del fundador viaja con la raíz Added

        await using var verify = fixture.CreateContext(new FakeTenantContext(null));
        Assert.Equal(1, await verify.Organizations.CountAsync());
        Assert.Equal(1, await verify.Memberships.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>Negativa de la allowlist: una membership de una organización que NO se está
    /// creando en el lote (ya persistida) NO es bootstrap — sin contexto de tenant se rechaza.</summary>
    [Fact]
    public async Task WithoutTenantContext_MembershipOfPreexistingOrganization_IsRejected()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        Guid organizationId;
        await using (var seed = fixture.CreateContext(new FakeTenantContext(null)))
        {
            var organization = Organization.Provision("Org Existente", "org-existente", null, Clock).Value;
            seed.Organizations.Add(organization);
            await seed.SaveChangesAsync();
            organizationId = organization.Id.Value;
        }

        await using var context = fixture.CreateContext(new FakeTenantContext(null));
        var existing = await context.Organizations.SingleAsync();
        existing.AddMembership(
            UserId.Create().Value,
            Role.Agent,
            MembershipStatus.Active,
            passwordChangeRequired: false,
            Clock);

        await Assert.ThrowsAsync<TenantWriteViolationException>(() => context.SaveChangesAsync());

        await using var verify = fixture.CreateContext(new FakeTenantContext(null));
        Assert.Equal(0, await verify.Memberships.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Contrato de auditoría (002, TenantId nullable) ----------

    [Fact]
    public async Task AuditLog_TenantClaimedAndMismatched_IsRejected()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var logger = new EfAuditLogger(context);

        await Assert.ThrowsAsync<TenantWriteViolationException>(() => logger.LogAsync(new AuditLogEntry(
            TenantId: TenantB, // reclama el tenant ajeno dentro del contexto de A: contaminación
            ActorId: Actor,
            Action: "LoginSuccess",
            Entity: "User",
            EntityId: Actor.ToString(),
            Diff: null,
            OccurredAt: Clock.UtcNow)));
    }

    /// <summary>Contrato 002 intacto (D5): entradas de rutas anónimas que resuelven el actor a
    /// posteriori (login/lockout/retención) se admiten con contexto sin tenant.</summary>
    [Fact]
    public async Task AuditLog_TenantClaimed_WithoutTenantContext_IsAccepted()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(null));
        var logger = new EfAuditLogger(context);

        await logger.LogAsync(new AuditLogEntry(
            TenantId: TenantA,
            ActorId: Actor,
            Action: "LoginSuccess",
            Entity: "User",
            EntityId: Actor.ToString(),
            Diff: null,
            OccurredAt: Clock.UtcNow));

        Assert.Equal(1, await context.AuditLogs.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>Contrato 002: entradas SIN tenant (intentos previos a derivar el tenant) se
    /// admiten — quedan huérfanas e invisibles para todos los tenants (filtro de lectura).</summary>
    [Fact]
    public async Task AuditLog_NullTenant_WithoutTenantContext_IsAccepted()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(null));
        var logger = new EfAuditLogger(context);

        await logger.LogAsync(new AuditLogEntry(
            TenantId: null,
            ActorId: null,
            Action: "LoginFailed",
            Entity: "User",
            EntityId: null,
            Diff: null,
            OccurredAt: Clock.UtcNow));

        Assert.Equal(1, await context.AuditLogs.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task AuditLog_MatchingTenant_IsAccepted()
    {
        await using var fixture = InterceptorSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var logger = new EfAuditLogger(context);

        await logger.LogAsync(new AuditLogEntry(
            TenantId: TenantA,
            ActorId: Actor,
            Action: "IncidentResolved",
            Entity: "Incident",
            EntityId: Guid.NewGuid().ToString(),
            Diff: null,
            OccurredAt: Clock.UtcNow));

        Assert.Equal(1, await context.AuditLogs.CountAsync());
    }

    // ---------- helpers ----------

    private static Incident CreateIncident(Guid tenant, string reference, string title)
        => Incident.Create(
            TicketingOrganizationId.From(tenant),
            reference,
            title,
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Actor),
            Clock).Value;

    /// <summary>BD SQLite en memoria con la MIGRACIÓN real aplicada; cada contexto monta el
    /// interceptor en sus opciones (mismo mecanismo que la composición DI de producción).</summary>
    private sealed class InterceptorSqliteFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private bool _migrated;

        private InterceptorSqliteFixture(SqliteConnection connection) => _connection = connection;

        public static InterceptorSqliteFixture Create()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            return new InterceptorSqliteFixture(connection);
        }

        public FixedfyDbContext CreateContext(ITenantContext tenantContext)
        {
            var options = new DbContextOptionsBuilder<FixedfyDbContext>()
                .UseSqlite(_connection)
                .AddInterceptors(new TenantWriteInterceptor(tenantContext))
                .Options;

            var context = new FixedfyDbContext(options, tenantContext);
            if (!_migrated)
            {
                context.Database.Migrate();
                _migrated = true;
            }

            return context;
        }

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
