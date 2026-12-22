using System.Net;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Tarea BE-05/T6 (spec 004): batería negativa del job de retención y del borrado RGPD sobre el
/// host REAL con SQLite (patrón de <see cref="TwoFactorEndpointsTests"/>):
/// S-03 (candidato reactivado entre selección y commit ⇒ descartado con el decorador
/// <see cref="ReactivationRaceStore"/> y DOS contextos), umbral estricto de días, idempotencia
/// del segundo tick y el scan de diffs históricos del actor (S-12) tras la anonimización.
/// La confirmación en motores reales (Postgres/SQL Server) vive en
/// <see cref="TwoFactorNegativeDualDatabaseTests"/>.
/// </summary>
public sealed class RetentionAndPrivacyNegativeTests
{
    private const string ExportPath = "/api/v1/me/export";
    private const string DeleteMePath = "/api/v1/me";

    private const string AgentEmail = "agente-retencion@fixedfy.test";

    // ------------------------------------------------------------------ S-03: carrera job-vs-reactivación

    /// <summary>El tick del job —vía el RUNNER real y el comando de Application— revalida el
    /// estado VIGENTE de las memberships dentro de la transacción: si la membership del
    /// candidato fue reactivada entre la selección (GetCandidatesAsync) y el commit, el
    /// candidato se DESCARTA y el usuario queda intacto (S-03, H-14: sin auditoría).</summary>
    [Fact]
    public async Task Tick_CandidateReactivatedBetweenSelectionAndCommit_IsDiscardedAndNotAnonymized()
    {
        var race = new ReactivationRace();
        using var factory = TwoFactorTestSupport.CreateFactory(
            new Dictionary<string, string?> { ["Retention:DeactivatedUsers:Days"] = "1" },
            configureTestServices: services =>
            {
                // Decorador de carrera S-03 sobre el almacén real: la exención H1 sigue siendo
                // el RetentionCandidateStore de producto; el decorador solo añade el disparo.
                services.AddScoped<RetentionCandidateStore>();
                services.RemoveAll<IRetentionCandidateStore>();
                services.AddScoped<IRetentionCandidateStore>(sp => new ReactivationRaceStore(
                    sp.GetRequiredService<RetentionCandidateStore>(),
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    race));
            });

        await SeedDeactivatedCandidateAsync(factory, "agente-reactivado@fixedfy.test", daysAgo: 100, race);

        // Pre-chequeo: el criterio grueso SÍ selecciona al candidato (estado desactivado viejo).
        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<RetentionCandidateStore>();
            var candidates = await store.GetCandidatesAsync(DateTimeOffset.UtcNow.AddDays(-1));
            Assert.Contains(race.UserId, candidates.Select(candidate => candidate.UserId));
        }

        // Tick por el RUNNER real (scope nuevo → comando de Application por MediatR).
        var runner = factory.Services.GetRequiredService<RetentionAnonymizationJobRunner>();
        var outcome = await runner.ExecuteTickAsync();

        Assert.True(outcome.Executed);
        Assert.False(outcome.Failed);
        Assert.Equal(1, outcome.Examined);
        Assert.Equal(1, outcome.Skipped);
        Assert.Equal(0, outcome.Anonymized);

        // El candidato NO se anonimizó y su membership quedó REACTIVADA (DeactivatedAt limpiado).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var users = await db.Users.ToListAsync();
            var agent = Assert.Single(users, candidate => candidate.Email.Value == "agente-reactivado@fixedfy.test");
            Assert.False(agent.IsAnonymized);
            Assert.False(agent.IsActive);

            var memberships = await db.Memberships.IgnoreQueryFilters().ToListAsync();
            var membership = Assert.Single(memberships, candidate => candidate.UserId.Value == race.UserId);
            Assert.Equal(MembershipStatus.Active.Value, membership.Status.Value);
            Assert.Null(membership.DeactivatedAt);
        }

        // H-14: sin anonimización NO hay auditoría de retención.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var audits = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(log => log.Action == "RetentionAnonymized")
                .ToListAsync();
            Assert.Empty(audits);
        }
    }

    // ------------------------------------------------------------------ umbral estricto (US-8)

    /// <summary>Umbral estricto (≥Days): con Days=90 un candidato desactivado hace 100 días se
    /// anonimiza y uno desactivado hace 89 días NO (89 &lt; 90), en el MISMO tick.</summary>
    [Fact]
    public async Task Tick_ThresholdIsStrict_RecentDeactivationIsNeverAnonymized()
    {
        var race = new ReactivationRace();
        using var factory = TwoFactorTestSupport.CreateFactory(); // Days=90 por defecto

        var eligible = await SeedDeactivatedCandidateAsync(
            factory, "retencion-viejo@fixedfy.test", daysAgo: 100, race);
        var recent = await SeedDeactivatedCandidateAsync(
            factory, "retencion-reciente@fixedfy.test", daysAgo: 89, race);

        var runner = factory.Services.GetRequiredService<RetentionAnonymizationJobRunner>();
        var outcome = await runner.ExecuteTickAsync();

        Assert.True(outcome.Executed);
        Assert.Equal(1, outcome.Examined);
        Assert.Equal(1, outcome.Anonymized);
        Assert.Equal(0, outcome.Skipped);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var users = await db.Users.ToListAsync();

            // Por ID: tras la anonimización el email del elegible YA es el placeholder canónico.
            var oldUser = Assert.Single(users, candidate => candidate.Id.Value == eligible);
            Assert.True(oldUser.IsAnonymized);
            Assert.Equal($"deleted-{eligible:N}@anonymized.invalid", oldUser.Email.Value);

            var recentUser = Assert.Single(users, candidate => candidate.Id.Value == recent);
            Assert.False(recentUser.IsAnonymized);
            Assert.Equal("retencion-reciente@fixedfy.test", recentUser.Email.Value);
        }
    }

    // ------------------------------------------------------------------ idempotencia (US-8)

    /// <summary>El tick es IDEMPOTENTE: el segundo pase sobre el mismo estado es NoOp observable
    /// (el usuario ya anonimizado ya no es candidato) y NO duplica la auditoría.</summary>
    [Fact]
    public async Task Tick_IsIdempotent_SecondTickIsNoOpWithoutDuplicateAudit()
    {
        var race = new ReactivationRace();
        using var factory = TwoFactorTestSupport.CreateFactory(
            new Dictionary<string, string?> { ["Retention:DeactivatedUsers:Days"] = "1" });

        await SeedDeactivatedCandidateAsync(factory, "retencion-idempotente@fixedfy.test", daysAgo: 100, race);

        var runner = factory.Services.GetRequiredService<RetentionAnonymizationJobRunner>();

        var first = await runner.ExecuteTickAsync();
        Assert.True(first.Executed);
        Assert.Equal(1, first.Examined);
        Assert.Equal(1, first.Anonymized);

        var second = await runner.ExecuteTickAsync();
        Assert.True(second.Executed);
        Assert.Equal(0, second.Examined);
        Assert.Equal(0, second.Anonymized);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var audits = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(log => log.Action == "RetentionAnonymized")
                .ToListAsync();
            var audit = Assert.Single(audits);

            // H-14: actor SISTEMA (null), tenant null y diff sin email/PII.
            Assert.Null(audit.ActorId);
            Assert.Null(audit.TenantId);
            Assert.Null(audit.Diff);
        }
    }

    // ------------------------------------------------------------------ S-12: scan de diffs históricos

    /// <summary>S-12: tras anonimizar un usuario (DELETE /me real), los diffs históricos de la
    /// auditoría del actor NO contienen su email en claro. Si algún diff lo contuviera, el test
    /// FALLA y se reporta como hallazgo para triage (sin scrub dirigido en este cambio).</summary>
    [Fact]
    public async Task DeleteMe_HistoricAuditDiffs_NeverContainActorEmailInClear()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory); // admin de control (la org lo exige)
        var agentId = await TwoFactorTestSupport.SeedUserAsync(
            factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);

        // Historia real del actor: activación de 2FA (TwoFactorSetup/TwoFactorActivated)...
        var (_, secret) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory, AgentEmail);
        // ...sesión por verify (TwoFactorLoginSuccess)...
        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory, AgentEmail);
        // ...export RGPD (AccountExported)...
        using (var export = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, ExportPath), accessToken)))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        }

        // ...y supresión de la cuenta (AccountDeleted) con TOTP vigente.
        using (var deleted = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath,
                $$"""{"password":{{Json(TwoFactorTestSupport.Password)}},"code":{{Json(TestTotp.Compute(secret, DateTimeOffset.UtcNow))}}}"""),
            accessToken)))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

            // El usuario quedó anonimizado con el placeholder canónico (sin rastro del email).
            var users = await db.Users.ToListAsync();
            var agent = Assert.Single(users, candidate => candidate.Id.Value == agentId);
            Assert.True(agent.IsAnonymized);
            Assert.Equal($"deleted-{agentId:N}@anonymized.invalid", agent.Email.Value);

            // La auditoría del actor permanece INTACTA (el GUID no es PII) y SIN el email en
            // claro en NINGÚN diff (S-12 — scan sobre el histórico completo del actor).
            var actorEntries = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(log => log.ActorId == agentId || log.EntityId == agentId.ToString())
                .ToListAsync();

            Assert.NotEmpty(actorEntries);
            Assert.Contains(actorEntries, log => log.Action == "AccountDeleted" && log.ActorId == agentId);
            Assert.All(actorEntries, log => Assert.DoesNotContain(
                AgentEmail, log.Diff ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        }
    }

    // ---------- helpers ----------

    /// <summary>
    /// Siembra un CANDIDATO de retención por la ruta de dominio (raíz): usuario con membership
    /// desactivada y el usuario INACTIVO. El estado que ningún camino de Admin alcanza aún
    /// (desactivar el <c>User</c>) y el retrodataje histórico de <c>DeactivatedAt</c> se aplican
    /// con el change tracker de EF — técnica estándar de seed (agnóstica de motor, AGENTS §4).
    /// Devuelve el id del usuario candidato y deja <paramref name="race"/> configurado.
    /// </summary>
    private static async Task<Guid> SeedDeactivatedCandidateAsync(
        FixedfyApiFactory factory,
        string email,
        int daysAgo,
        ReactivationRace race)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        // D4 (spec 016, DB-002): el seeding de soporte corre fuera de cualquier request — sin
        // tenant en el contexto DI — así que usa su PROPIO contexto de semilla con el tenant que
        // siembra (patrón del DevSeedRunner; ver TestTenantSeed.CreateSeedContext).
        await using var db = TestTenantSeed.CreateSeedContext(
            services, TwoFactorTestSupport.TenantA);
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();
        await db.Database.MigrateAsync();

        // DB-001: la migración ya no siembra la organización test-tenant — helper compartido.
        await TestTenantSeed.EnsureTestTenantAsync(db, clock);

        // Admin de control con email ÚNICO por candidato (el email es único GLOBAL).
        var control = User.Create(
            Email.Create($"control-{email}").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;
        var agent = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        var organization = await db.Organizations
            .Include(candidate => candidate.Memberships)
            .SingleAsync(candidate => candidate.Id == OrganizationId.From(TwoFactorTestSupport.TenantA));

        Assert.True(organization
            .AddMembership(control.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock)
            .IsSuccess);
        Assert.True(organization
            .AddMembership(agent.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, clock)
            .IsSuccess);

        var membership = organization.Memberships.Single(candidate => candidate.UserId == agent.Id);
        Assert.True(organization.SetStatus(membership.Id, MembershipStatus.Deactivated, clock).IsSuccess);
        agent.Deactivate();

        db.Users.AddRange(control, agent);
        await db.SaveChangesAsync();

        db.Entry(membership).Property(nameof(Membership.DeactivatedAt)).CurrentValue =
            clock.UtcNow.AddDays(-daysAgo);
        await db.SaveChangesAsync();

        race.Configure(agent.Id.Value, organization.Id.Value);
        return agent.Id.Value;
    }

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
