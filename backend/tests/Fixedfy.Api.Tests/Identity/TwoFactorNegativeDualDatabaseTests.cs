using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Tarea BE-05/T6 (spec 004): batería NEGATIVA de 2FA/privacidad/retención contra PostgreSQL y
/// SQL Server REALES (service containers de CI, mismo patrón de
/// <see cref="AuthEndpointsDualDatabaseTests"/> y <see cref="TenancyNegativeDualDatabaseTests"/>;
/// sin Testcontainers). Complementa —sin duplicar— la batería offline HTTP de T5
/// (<see cref="TwoFactorEndpointsTests"/>) y las carreras offline de
/// <see cref="TwoFactorConcurrencyNegativeTests"/>:
/// flujo login-2FA→verify completo, lock a los 5 fallos con re-login, carreras H-06/S-05 en
/// motor real, anonimización transaccional de <c>DELETE /me</c> (H-07), invariante
/// <c>422 LastActiveAdmin</c> (H-17), y el job de retención real (aplicación, umbral estricto,
/// idempotencia y carrera S-03 con el decorador de <see cref="ReactivationRaceStore"/>).
/// </summary>
/// <remarks>
/// Sin las variables <c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> /
/// <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c> el test falla con mensaje claro: excluir en
/// local con <c>--filter "Requires!=docker"</c>.
/// </remarks>
public sealed class TwoFactorNegativeDualDatabaseTests
{
    private const string LoginPath = "/api/v1/auth/login";
    private const string VerifyPath = "/api/v1/auth/2fa/verify";
    private const string UsersPath = "/api/v1/users";
    private const string DeleteMePath = "/api/v1/me";

    private const string ControlEmail = "admin@fixedfy.test";
    private const string AgentEmail = "agente@fixedfy.test";

    private const string Password = "Admin123!";

    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly WebApplicationFactoryClientOptions CookieLessClient =
        TwoFactorTestSupport.CookieLessClient;

    // ------------------------------------------------ flujo login-2FA → verify (US-1/US-2, D6)

    /// <summary>El flujo completo de login en dos pasos se sostiene en el motor REAL: challenge
    /// opaco persistido (sin tokens ni cookie), verify con TOTP que emite la sesión con la cookie
    /// endurecida, y el token YA CONSUMIDO y el desconocido comparten el 401 uniforme.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task LoginAndVerify_TwoFactor_FullFlow_HoldsOnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        await SeedUserAsync(database, ControlEmail, Password, Role.TenantAdmin);
        await TwoFactorTestSupport.EnableTwoFactorAsync(database.Factory);

        var client = database.Factory.CreateClient(CookieLessClient);
        var (challenge, expiresIn) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        Assert.False(string.IsNullOrWhiteSpace(challenge));
        Assert.Equal(300, expiresIn);

        var code = TestTotp.Compute(
            await TwoFactorTestSupport.SecretOfAsync(database.Factory, ControlEmail),
            DateTimeOffset.UtcNow);
        using var verified = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(code)}}}"""));

        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        using (var document = JsonDocument.Parse(await verified.Content.ReadAsStringAsync()))
        {
            var root = document.RootElement;
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("access-token").GetString()));
            Assert.False(root.GetProperty("two-factor-required").GetBoolean());
        }

        var setCookies = verified.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join(";", values)
            : string.Empty;
        Assert.Contains("refreshToken=", setCookies, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", setCookies, StringComparison.OrdinalIgnoreCase);

        // El challenge es de UN solo uso: el reuso y el token desconocido comparten 401 (sin oráculo).
        using var reused = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(code)}}}"""));
        var (reusedStatus, reusedCode, reusedDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(reused);

        using var unknown = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(new string('A', 43))}},"code":{{Json(code)}}}"""));
        var (unknownStatus, unknownCode, unknownDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(unknown);

        Assert.Equal(HttpStatusCode.Unauthorized, reusedStatus);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownStatus);
        Assert.Equal("TwoFactorTokenInvalid", reusedCode);
        Assert.Equal("TwoFactorTokenInvalid", unknownCode);
        Assert.Equal(reusedDetail, unknownDetail);

        // La sesión emitida es OPERABLE: la cookie endurecida renueva el access token.
        var cookie = TwoFactorTestSupport.GetRefreshCookie(verified);
        Assert.False(string.IsNullOrWhiteSpace(cookie));
        var refreshRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshRequest.Headers.TryAddWithoutValidation("Cookie", $"refreshToken={cookie}");
        using var refreshed = await client.SendAsync(refreshRequest);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }

    // ------------------------------------------------ lock de challenge (US-2, regla §6-1)

    /// <summary>5 fallos sobre el mismo challenge ⇒ 403 TwoFactorLocked en el motor REAL, el
    /// challenge bloqueado no acepta ni el código correcto, y el re-login recupera con un
    /// challenge NUEVO (máx. 1 activo; el bloqueado se sustituye).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Verify_FiveWrongCodes_LocksChallengeAndReLoginRecovers_HoldsOnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        await SeedUserAsync(database, ControlEmail, Password, Role.TenantAdmin);
        var (_, secret) = await TwoFactorTestSupport.EnableTwoFactorAsync(database.Factory);

        var client = database.Factory.CreateClient(CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        HttpResponseMessage last = null!;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            last?.Dispose();
            last = await client.SendAsync(TwoFactorTestSupport.Post(
                VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"00000{attempt}"}"""));

            if (attempt < 5)
            {
                Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);
            }
        }

        var (lockedStatus, lockedCode, lockedDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(last);
        Assert.Equal(HttpStatusCode.Forbidden, lockedStatus);
        Assert.Equal("TwoFactorLocked", lockedCode);
        Assert.False(string.IsNullOrWhiteSpace(lockedDetail));

        // El challenge bloqueado tampoco acepta el código CORRECTO.
        var correctCode = TestTotp.Compute(secret, DateTimeOffset.UtcNow);
        using var lockedTry = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(correctCode)}}}"""));
        Assert.Equal(HttpStatusCode.Forbidden, lockedTry.StatusCode);

        // Re-login: challenge nuevo (el bloqueado se sustituye) y verify con éxito.
        var (newChallenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);
        Assert.NotEqual(challenge, newChallenge);

        using var recovered = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(newChallenge)}},"code":{{Json(correctCode)}}}"""));
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    // ------------------------------------------------ carreras en motor real (H-06 / S-05)

    /// <summary>H-06 en motor REAL: dos verify que FALLAN en paralelo sobre el mismo challenge
    /// nunca pierden el incremento de <c>FailedCount</c> (token de concurrencia + reintento
    /// H-06 del handler) y el 5º fallo en total SIEMPRE bloquea.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Verify_ConcurrentWrongCodes_NeverLoseFailures_AndFifthLocks_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        await SeedUserAsync(database, ControlEmail, Password, Role.TenantAdmin);
        await TwoFactorTestSupport.EnableTwoFactorAsync(database.Factory);

        var client = database.Factory.CreateClient(CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        var first = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"000001"}"""));
        var second = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"000002"}"""));
        await Task.WhenAll(first, second);

        using (var firstResponse = first.Result)
        using (var secondResponse = second.Result)
        {
            Assert.All(
                new[] { firstResponse, secondResponse },
                response => Assert.True(
                    (int)response.StatusCode < 500,
                    $"5xx en la carrera del challenge: {(int)response.StatusCode}"));
            Assert.Equal(
                2,
                new[] { firstResponse, secondResponse }.Count(response =>
                    response.StatusCode == HttpStatusCode.BadRequest));
        }

        // Ambos fallos quedaron contados (H-06: el perdedor releyó y reintentó su incremento).
        Assert.Equal(2, await ReadFailedCountAsync(database));

        HttpResponseMessage? last = null;
        for (var attempt = 3; attempt <= 5; attempt++)
        {
            last?.Dispose();
            last = await client.SendAsync(TwoFactorTestSupport.Post(
                VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"00000{attempt}"}"""));
            if (attempt < 5)
            {
                Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);
            }
        }

        var (lockedStatus, lockedCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(last!);
        Assert.Equal(HttpStatusCode.Forbidden, lockedStatus);
        Assert.Equal("TwoFactorLocked", lockedCode);
    }

    /// <summary>S-05 en motor REAL: dos verify PARALELOS con el MISMO recovery code no usado
    /// emiten EXACTAMENTE una sesión (el perdedor cae en el token de concurrencia <c>UsedAt</c>
    /// y responde el 401 uniforme sin emitir tokens).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Verify_ConcurrentSameRecoveryCode_IssuesExactlyOneSession_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        var userId = await SeedUserAsync(database, ControlEmail, Password, Role.TenantAdmin);
        var (codes, _) = await TwoFactorTestSupport.EnableTwoFactorAsync(database.Factory);

        var client = database.Factory.CreateClient(CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        // Línea base: el login que activó el 2FA ya emitió SU sesión; la carrera añade UNA.
        var tokensBefore = await CountRefreshTokensAsync(database, userId);

        var first = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(codes[0])}}}"""));
        var second = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(codes[0])}}}"""));
        await Task.WhenAll(first, second);

        using var winner = first.Result;
        using var loser = second.Result;
        var statuses = new[] { winner.StatusCode, loser.StatusCode };

        Assert.All(statuses, status => Assert.True(
            (int)status < 500, $"5xx en la carrera del recovery code: {(int)status}"));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Unauthorized));

        var (_, loserCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(
            winner.StatusCode == HttpStatusCode.OK ? loser : winner);
        Assert.Equal("TwoFactorTokenInvalid", loserCode);

        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

            // EXACTAMENTE UNA sesión NUEVA por la carrera (el perdedor no confirmó su INSERT).
            var tokens = await db.RefreshTokens.ToListAsync();
            Assert.Equal(tokensBefore + 1, tokens.Count(token => token.UserId.Value == userId));

            // El código quedó consumido UNA sola vez (S-05: UPDATE … WHERE UsedAt IS NULL).
            var users = await db.Users.Include(user => user.RecoveryCodes).ToListAsync();
            var user = Assert.Single(users, candidate => candidate.Id.Value == userId);
            Assert.Equal(1, user.RecoveryCodes.Count(code => code.IsUsed));
        }
    }

    // ------------------------------------------------ DELETE /me (US-7, H-07/H-17)

    /// <summary>Anonimización TRANSACCIONAL en el motor REAL: el usuario queda anonimizado en
    /// sitio con el placeholder canónico, su membership Desactivada CON <c>DeactivatedAt</c>,
    /// el login posterior es 401 uniforme y la auditoría permanece INTACTA con el GUID del
    /// actor (no es PII; S-12: el diff de <c>AccountDeleted</c> tampoco lleva el email).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DeleteMe_AnonymizesAccountTransactionally_AndKeepsAudit_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        await SeedUserAsync(database, ControlEmail, Password, Role.TenantAdmin); // admin de control
        var agentId = await SeedUserAsync(database, AgentEmail, Password, Role.Agent);

        var client = database.Factory.CreateClient(CookieLessClient);
        var (agentToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail, Password);

        using var deleted = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath, $$"""{"password":{{Json(Password)}}}"""), agentToken));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var users = await db.Users.ToListAsync();

            // Anonimización EN SITIO con placeholder irreversible (sin rastro del email).
            var agent = Assert.Single(users, candidate => candidate.Id.Value == agentId);
            Assert.True(agent.IsAnonymized);
            Assert.False(agent.IsActive);
            Assert.Equal($"deleted-{agentId:N}@anonymized.invalid", agent.Email.Value);
            Assert.Null(agent.TwoFactorSecret);

            // La membership quedó Desactivada CON instantáneo (H-08: fijado por la raíz).
            var memberships = await db.Memberships.IgnoreQueryFilters().ToListAsync();
            var membership = Assert.Single(memberships, candidate => candidate.UserId.Value == agentId);
            Assert.Equal(MembershipStatus.Deactivated.Value, membership.Status.Value);
            Assert.NotNull(membership.DeactivatedAt);

            // La auditoría del actor permanece INTACTA (GUID, no PII) y sin email en el diff.
            var audit = Assert.Single(
                await db.AuditLogs
                    .IgnoreQueryFilters()
                    .Where(log => log.Action == "AccountDeleted")
                    .ToListAsync(),
                log => log.ActorId == agentId);
            Assert.DoesNotContain(AgentEmail, audit.Diff ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        // El login con las credenciales antiguas ya no emite sesión (401 uniforme, sin oráculo).
        using var relapse = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json(AgentEmail)}},"password":{{Json(Password)}}}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, relapse.StatusCode);
        Assert.Null(TwoFactorTestSupport.GetRefreshCookie(relapse));

        // El admin de CONTROL queda operativo (el borrado no tocó a terceros).
        var (controlToken, _) = await TwoFactorTestSupport.LoginAsync(client, ControlEmail, Password);
        using var directory = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), controlToken));
        Assert.Equal(HttpStatusCode.OK, directory.StatusCode);
    }

    /// <summary>H-17 en motor REAL: el ÚLTIMO admin activo de la organización no puede borrar su
    /// cuenta ⇒ 422 LastActiveAdmin ANTES de mutar nada. El admin de control sirve de testigo:
    /// se desactiva primero para que el target quede como único admin activo; tras el 422 la
    /// cuenta sigue plenamente operativa.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DeleteMe_LastActiveAdmin_Returns422LastActiveAdmin_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        var controlAdminId = await SeedUserAsync(database, ControlEmail, Password, Role.TenantAdmin);
        var targetAdminId = await SeedUserAsync(database, "admin-target@fixedfy.test", Password, Role.TenantAdmin);

        var client = database.Factory.CreateClient(CookieLessClient);
        var (targetToken, _) = await TwoFactorTestSupport.LoginAsync(client, "admin-target@fixedfy.test", Password);

        // El admin de control se retira (transición legítima: el target queda como único admin).
        using var deactivated = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{controlAdminId}")
            {
                Content = new StringContent("{\"status\":\"deactivated\"}", Encoding.UTF8, "application/json"),
            }, targetToken));
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        using var conflict = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath, $$"""{"password":{{Json(Password)}}}"""), targetToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(conflict);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("LastActiveAdmin", code);

        // NADA se mutó ante el 422: el admin sigue iniciando sesión (cuenta operativa).
        using var login = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json("admin-target@fixedfy.test")}},"password":{{Json(Password)}}}"""));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // ------------------------------------------------ job de retención real (US-8, S-03/S-04/H-14)

    /// <summary>El tick REAL (comando de Application vía MediatR) en motor REAL: el candidato
    /// elegible (100 días) se anonimiza, el de 89 días NO pasa el umbral estricto (Days=90), el
    /// segundo tick es NoOp idempotente y la auditoría de retención es única, de sistema y sin
    /// PII (H-14).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task RetentionTick_AppliesEligibleCandidate_SkipsStrictThreshold_AndIsIdempotent_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        var eligibleId = (await SeedDeactivatedUserAsync(database, "retencion-viejo@fixedfy.test", daysAgo: 100)).UserId;
        var recentId = (await SeedDeactivatedUserAsync(database, "retencion-reciente@fixedfy.test", daysAgo: 89)).UserId;

        var first = await SendRetentionTickAsync(database);
        Assert.Equal(1, first.Examined);
        Assert.Equal(1, first.Anonymized);
        Assert.Equal(0, first.Skipped);

        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var users = await db.Users.ToListAsync();

            var eligible = Assert.Single(users, candidate => candidate.Id.Value == eligibleId);
            Assert.True(eligible.IsAnonymized);
            Assert.Equal($"deleted-{eligibleId:N}@anonymized.invalid", eligible.Email.Value);

            var recent = Assert.Single(users, candidate => candidate.Id.Value == recentId);
            Assert.False(recent.IsAnonymized);
            Assert.Equal("retencion-reciente@fixedfy.test", recent.Email.Value);

            var memberships = await db.Memberships.IgnoreQueryFilters().ToListAsync();
            var membership = Assert.Single(memberships, candidate => candidate.UserId.Value == eligibleId);
            Assert.Equal(MembershipStatus.Deactivated.Value, membership.Status.Value);
            Assert.NotNull(membership.DeactivatedAt);
        }

        // Idempotencia: el segundo tick NO vuelve a procesar al ya anonimizado.
        var second = await SendRetentionTickAsync(database);
        Assert.Equal(0, second.Examined);
        Assert.Equal(0, second.Anonymized);

        // Auditoría ÚNICA, de sistema (actor/tenant null) y sin email/PII en el diff (H-14).
        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var audits = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(log => log.Action == "RetentionAnonymized")
                .ToListAsync();
            var audit = Assert.Single(audits);
            Assert.Null(audit.ActorId);
            Assert.Null(audit.TenantId);
            Assert.Null(audit.Diff);
            Assert.DoesNotContain("retencion-viejo", audit.Diff ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ------------------------------------------------ job de retención real (US-8, S-03/S-04/H-14)

    /// <summary>DB-A-01 (AUD-01, US-8/V14.2.7) en motor REAL: el tick usa la variante del
    /// repositorio CON Include, de modo que el candidato con 2FA activada (bloque de códigos +
    /// challenge pendiente) queda SIN filas hijas tras la anonimización (delete-orphan emite los
    /// DELETE reales en BD): cero filas en <c>RecoveryCodes</c> y <c>TwoFactorChallenges</c>,
    /// usuario anonimizado y el segundo tick NoOp idempotente.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task RetentionTick_TwoFactorCandidate_RemovesChildRows_AndIsIdempotent_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        var candidateId = await SeedDeactivatedUserWithTwoFactorAsync(
            database, "retencion-2fa@fixedfy.test", daysAgo: 100);

        // Línea base: las filas hijas EXISTEN en BD antes del tick (el bug DB-A-01 era que el
        // tick no las veía ni las borraba).
        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var candidate = await db.Users
                .Include(user => user.TwoFactorChallenges)
                .Include(user => user.RecoveryCodes)
                .SingleAsync(user => user.Id == Fixedfy.Domain.Identity.ValueObjects.UserId.From(candidateId));
            Assert.Single(candidate.TwoFactorChallenges);
            Assert.Equal(2, candidate.RecoveryCodes.Count);
        }

        var first = await SendRetentionTickAsync(database);
        Assert.Equal(1, first.Examined);
        Assert.Equal(1, first.Anonymized);
        Assert.Equal(0, first.Skipped);

        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

            // Tras recargar SIN estado en memoria: 0 filas hijas por el UserId del candidato.
            var candidate = await db.Users
                .Include(user => user.TwoFactorChallenges)
                .Include(user => user.RecoveryCodes)
                .SingleAsync(user => user.Id == Fixedfy.Domain.Identity.ValueObjects.UserId.From(candidateId));
            Assert.True(candidate.IsAnonymized);
            Assert.False(candidate.IsActive);
            Assert.False(candidate.TwoFactorEnabled);
            Assert.Null(candidate.TwoFactorSecret);
            Assert.Empty(candidate.TwoFactorChallenges);
            Assert.Empty(candidate.RecoveryCodes);

            var memberships = await db.Memberships.IgnoreQueryFilters().ToListAsync();
            var membership = Assert.Single(memberships, item => item.UserId.Value == candidateId);
            Assert.Equal(MembershipStatus.Deactivated.Value, membership.Status.Value);
        }

        // Idempotencia: el segundo tick NO vuelve a procesar al ya anonimizado.
        var second = await SendRetentionTickAsync(database);
        Assert.Equal(0, second.Examined);
        Assert.Equal(0, second.Anonymized);
        Assert.Equal(0, second.Skipped);
    }

    /// <summary>S-03 en motor REAL: la membership del candidato se REACTIVA (mutación legítima de
    /// la raíz, en otro contexto) entre la selección del job y su commit; la re-validación del
    /// tick la detecta y el candidato se DESCARTA sin anonimizar (con el decorador
    /// <see cref="ReactivationRaceStore"/> instalado en el host real).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task RetentionTick_CandidateReactivatedBetweenSelectionAndCommit_IsDiscarded_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        var race = new ReactivationRace();
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider,
            connectionVariable,
            configureTestServices: services =>
            {
                services.AddScoped<RetentionCandidateStore>();
                services.RemoveAll<IRetentionCandidateStore>();
                services.AddScoped<IRetentionCandidateStore>(sp => new ReactivationRaceStore(
                    sp.GetRequiredService<RetentionCandidateStore>(),
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    race));
            });

        var (candidateId, organizationId) = await SeedDeactivatedUserAsync(
            database, "retencion-reactivado@fixedfy.test", daysAgo: 100);
        race.Configure(candidateId, organizationId);

        var result = await SendRetentionTickAsync(database);
        Assert.Equal(1, result.Examined);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Anonymized);

        await using (var scope = database.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var users = await db.Users.ToListAsync();
            var candidate = Assert.Single(users, user => user.Id.Value == candidateId);
            Assert.False(candidate.IsAnonymized);
            Assert.Equal("retencion-reactivado@fixedfy.test", candidate.Email.Value);

            var memberships = await db.Memberships.IgnoreQueryFilters().ToListAsync();
            var membership = Assert.Single(memberships, user => user.UserId.Value == candidateId);
            Assert.Equal(MembershipStatus.Active.Value, membership.Status.Value);
            Assert.Null(membership.DeactivatedAt);

            var audits = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(log => log.Action == "RetentionAnonymized")
                .ToListAsync();
            Assert.Empty(audits);
        }
    }

    // ---------- helpers ----------

    /// <summary>Envía el comando del tick por el MISMO camino del job (MediatR, scope propio).</summary>
    private static async Task<RetentionTickResult> SendRetentionTickAsync(
        AuthEndpointsDualDatabaseTests.DualDatabase database)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var result = await sender.Send(new RetentionAnonymizationTickCommand(), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error.Description);
        return result.Value;
    }

    private static async Task<int> ReadFailedCountAsync(AuthEndpointsDualDatabaseTests.DualDatabase database)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var users = await db.Users.Include(user => user.TwoFactorChallenges).ToListAsync();
        var user = Assert.Single(users);
        return Assert.Single(user.TwoFactorChallenges).FailedCount;
    }

    private static async Task<int> CountRefreshTokensAsync(
        AuthEndpointsDualDatabaseTests.DualDatabase database,
        Guid userId)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var tokens = await db.RefreshTokens.ToListAsync();
        return tokens.Count(token => token.UserId.Value == userId);
    }

    /// <summary>Seed directo por BD (patrón de <c>AuthEndpointsDualDatabaseTests</c>): usuario con
    /// contraseña operativa y membership activa en su organización (vía la raíz).</summary>
    private static async Task<Guid> SeedUserAsync(
        AuthEndpointsDualDatabaseTests.DualDatabase database,
        string email,
        string password,
        Role role)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        // D4 (spec 016, DB-002): el seed corre fuera de request — sin tenant en el contexto DI —
        // así que usa su PROPIO contexto de semilla con el tenant que siembra (ver
        // TestTenantSeed.CreateSeedContext).
        await using var db = TestTenantSeed.CreateSeedContext(services, TwoFactorTestSupport.TenantA);
        var hasher = services.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(hasher.Hash(password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var organization = await GetOrCreateSeedOrganizationAsync(db, clock);
        var addResult = organization.AddMembership(
            user.Id, role, MembershipStatus.Active, passwordChangeRequired: false, clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();

        return user.Id.Value;
    }

    /// <summary>
    /// Siembra un candidato de retención DESACTIVADO con estado 2FA COMPLETO por la ruta de
    /// dominio (enrolamiento → confirmación → bloque de códigos → challenge pendiente): es el
    /// estado que la anonimización US-8 debe limpiar de la BD (DB-A-01). Igual retrodata del
    /// <c>DeactivatedAt</c> con el change tracker (agnóstico de motor).
    /// </summary>
    private static async Task<Guid> SeedDeactivatedUserWithTwoFactorAsync(
        AuthEndpointsDualDatabaseTests.DualDatabase database,
        string email,
        int daysAgo)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        // D4 (spec 016, DB-002): el seed corre fuera de request — sin tenant en el contexto DI —
        // así que usa su PROPIO contexto de semilla con el tenant que siembra (ver
        // TestTenantSeed.CreateSeedContext).
        await using var db = TestTenantSeed.CreateSeedContext(services, TwoFactorTestSupport.TenantA);
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var agent = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        // 2FA activa con SU estado en filas hijas: códigos de recuperación + challenge pendiente.
        Assert.True(agent
            .BeginTwoFactorEnrollment(Fixedfy.Domain.Identity.ValueObjects.TwoFactorSecret.Create("cipher-opaca").Value, clock)
            .IsSuccess);
        Assert.True(agent.ConfirmTwoFactor(clock).IsSuccess);
        Assert.True(agent.ReplaceRecoveryCodes(["hash-code-1", "hash-code-2"], clock).IsSuccess);
        Assert.True(agent.IssueTwoFactorChallenge(
            Fixedfy.Application.Identity.Security.ChallengeTokenHasher.Hash("token-opaco-pendiente"),
            TimeSpan.FromMinutes(5),
            clock).IsSuccess);

        // Admin de control con email ÚNICO (invariante de último admin de la raíz).
        var control = User.Create(
            Email.Create($"control-{email}").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        var organization = await GetOrCreateSeedOrganizationAsync(db, clock);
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

        return agent.Id.Value;
    }

    /// <summary>
    /// Siembra un candidato de retención DESACTIVADO por la ruta de dominio (raíz) — el usuario
    /// queda inactivo (estado que ningún camino de Admin alcanza aún) y su
    /// <c>DeactivatedAt</c> se retrodata con el change tracker (agnóstico de motor, AGENTS §4;
    /// equivalente al «UPDATE del helper» del plan, sin SQL específico de proveedor).
    /// </summary>
    private static async Task<(Guid UserId, Guid OrganizationId)> SeedDeactivatedUserAsync(
        AuthEndpointsDualDatabaseTests.DualDatabase database,
        string email,
        int daysAgo)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        // D4 (spec 016, DB-002): el seed corre fuera de request — sin tenant en el contexto DI —
        // así que usa su PROPIO contexto de semilla con el tenant que siembra (ver
        // TestTenantSeed.CreateSeedContext).
        await using var db = TestTenantSeed.CreateSeedContext(services, TwoFactorTestSupport.TenantA);
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var agent = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        // Admin de control con email ÚNICO (invariante de último admin de la raíz: toda
        // desactivación exige otro admin activo en la organización; así lo hace el seed offline).
        var control = User.Create(
            Email.Create($"control-{email}").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        var organization = await GetOrCreateSeedOrganizationAsync(db, clock);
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

        return (agent.Id.Value, organization.Id.Value);
    }

    /// <summary>Organización del seed con el id estable de <see cref="TwoFactorTestSupport.TenantA"/>
    /// (helper idempotente de <see cref="TestTenantSeed"/>; DB-001: la migración ya no la siembra):
    /// el id se fija sobre la raíz <c>Added</c> para que las memberships capturen ese id.</summary>
    private static Task<Organization> GetOrCreateSeedOrganizationAsync(
        FixedfyDbContext db,
        Fixedfy.Domain.Abstractions.IDateTimeProvider clock)
        => TestTenantSeed.EnsureOrganizationAsync(db, clock, TwoFactorTestSupport.TenantA);

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
