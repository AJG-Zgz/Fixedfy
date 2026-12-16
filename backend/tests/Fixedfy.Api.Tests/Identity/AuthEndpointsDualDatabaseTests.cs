using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Tarea 4.1/4.2: el MISMO contrato de autenticación de <see cref="AuthEndpointsTests"/> ejercitado
/// contra PostgreSQL y SQL Server REALES (service containers de CI), sin Testcontainers.
/// </summary>
/// <remarks>
/// <para>
/// Cada caso parte de la cadena de conexión exportada por el entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>),
/// sustituye SOLO el nombre de base de datos por <c>fixedfy_auth_&lt;guid N&gt;</c>, aplica
/// <c>MigrateAsync()</c> al inicio y <c>EnsureDeletedAsync()</c> en la limpieza (efectivamente el
/// <c>finally</c> del test): EF gestiona el DROP de ambos motores y cada ejecución queda aislada.
/// </para>
/// <para>
/// Los tests están marcados <c>[Trait("Requires","docker")]</c>: en local (sin Docker) no se
/// ejecutan con <c>--filter "Requires!=docker"</c>, solo compilan; en CI se habilitan con los
/// service containers del job <c>backend-integration-dual-db</c>. Sin Testcontainers: su
/// dependencia transitiva SSH.NET 2023.0.0 está marcada NU1903 (High).
/// </para>
/// <para>
/// Los parámetros de Argon2 se reducen por configuración (<c>Argon2:MemoryKb=8192</c>,
/// <c>Iterations=2</c>, <c>Parallelism=1</c>) para que el hash del seed sea rápido; el rate limit
/// se eleva a 100 salvo en el caso que lo mide. La clave de firma PEM es única por ejecución en
/// %TEMP%, igual que la suite SQLite, de modo que emisión y validación comparten material.
/// </para>
/// </remarks>
public sealed class AuthEndpointsDualDatabaseTests
{
    private const string LoginPath = "/api/v1/auth/login";
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";

    private const string Password = "Admin123!";
    private const string AdminEmail = "admin@fixedfy.test";
    private const string WrongPasswordEmail = "wrong-password@fixedfy.test";
    private const string LockoutEmail = "lockout@fixedfy.test";
    private const string NoTenantEmail = "no-tenant@fixedfy.test";
    private const string TenantAEmail = "tenant-a@fixedfy.test";
    private const string TenantBEmail = "tenant-b@fixedfy.test";

    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private const string TenantSlugHeader = "X-Tenant-Slug";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    /// <summary>
    /// Login correcto (contrato 200 + cookie endurecida) y credenciales inválidas (contraseña
    /// incorrecta y email inexistente comparten 401 <c>InvalidCredentials</c> y el mismo
    /// <c>detail</c>), más lockout a los 5 fallos consecutivos.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Login_ValidCredentials_InvalidCredentialsAndLockout_HoldOnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, AdminEmail, TenantA);
        await SeedUserAsync(database, WrongPasswordEmail, TenantA);
        await SeedUserAsync(database, LockoutEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        // --- Login correcto: token en el cuerpo, refresh SOLO en cookie endurecida ---
        using var success = await client.SendAsync(LoginRequest(AdminEmail, Password));
        var successBody = await success.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Equal("application/json", success.Content.Headers.ContentType?.MediaType);

        using (var document = JsonDocument.Parse(successBody))
        {
            var root = document.RootElement;
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("access-token").GetString()));
            Assert.Equal(900, root.GetProperty("expires-in").GetInt32());

            // El refresh token NUNCA viaja en el cuerpo (solo cookie httpOnly).
            Assert.False(root.TryGetProperty("refresh-token", out _));
            Assert.False(root.TryGetProperty("refreshToken", out _));
        }

        AssertRefreshCookieIsHardened(Assert.Single(SetCookieHeaders(success)));

        // --- Contraseña incorrecta y email inexistente: mismo 401, mismo detail ---
        using var wrongPassword = await client.SendAsync(LoginRequest(WrongPasswordEmail, "Wrong123!"));
        using var unknownEmail = await client.SendAsync(LoginRequest("missing@fixedfy.test", Password));
        var firstProblem = await ReadProblemAsync(wrongPassword);
        var secondProblem = await ReadProblemAsync(unknownEmail);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal("InvalidCredentials", firstProblem.Code);
        Assert.Equal(firstProblem.Code, secondProblem.Code);
        Assert.False(string.IsNullOrWhiteSpace(firstProblem.Detail));
        Assert.Equal(firstProblem.Detail, secondProblem.Detail);

        // --- Lockout: 5 fallos consecutivos ⇒ 403 AccountLocked + retry-after-seconds ---
        HttpResponseMessage? lastAttempt = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            lastAttempt?.Dispose();
            lastAttempt = await client.SendAsync(LoginRequest(LockoutEmail, "Wrong123!"));

            if (attempt < 5)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, lastAttempt.StatusCode);
            }
        }

        using var locked = lastAttempt!;
        var lockedProblem = await ReadProblemAsync(locked);

        Assert.Equal(HttpStatusCode.Forbidden, locked.StatusCode);
        Assert.Equal("AccountLocked", lockedProblem.Code);
        Assert.NotNull(lockedProblem.RetryAfterSeconds);
        Assert.True(lockedProblem.RetryAfterSeconds > 0);
    }

    /// <summary>
    /// Rate limit de login con <c>Auth:RateLimitLoginMax=1</c>: el segundo intento devuelve 429
    /// <c>RateLimitExceeded</c> con cabecera <c>Retry-After</c>.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Login_RateLimitExceeded_Returns429WithRetryAfter(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(
            provider,
            connectionVariable,
            new Dictionary<string, string?>
            {
                ["Auth:RateLimitLoginMax"] = "1",
            });
        await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        using var first = await client.SendAsync(LoginRequest(AdminEmail, Password));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await client.SendAsync(LoginRequest(AdminEmail, Password));
        var problem = await ReadProblemAsync(second);

        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Equal("RateLimitExceeded", problem.Code);
        Assert.True(second.Headers.TryGetValues("Retry-After", out var retryAfterValues));
        var retryAfter = Assert.Single(retryAfterValues!);
        Assert.True(int.Parse(retryAfter, System.Globalization.CultureInfo.InvariantCulture) > 0);
    }

    /// <summary>
    /// Refresh rotativo: el token válido rota la cookie, el reuso del anterior devuelve 401
    /// <c>TokenReused</c> con revocación en cascada, y un token expirado devuelve 401
    /// <c>RefreshExpired</c> borrando la cookie.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Refresh_RotationReuseAndExpiration_HoldOnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var userId = await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        var (_, firstCookie) = await LoginAsync(client, AdminEmail, Password);

        using var rotated = await SendWithCookieAsync(client, RefreshPath, firstCookie);
        var rotatedCookie = GetRefreshCookie(rotated);

        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(rotatedCookie));
        Assert.NotEqual(firstCookie, rotatedCookie);

        // Reuso del token ya rotado: 401 TokenReused y cascada sobre TODOS los tokens del usuario.
        using var reused = await SendWithCookieAsync(client, RefreshPath, firstCookie);
        var reusedProblem = await ReadProblemAsync(reused);

        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.Equal("TokenReused", reusedProblem.Code);
        Assert.Equal(string.Empty, GetRefreshCookie(reused));

        var tokens = await ReadRefreshTokensAsync(database, userId);
        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.NotNull(token.RevokedAt));

        // Token expirado sembrado directamente: 401 RefreshExpired y cookie borrada.
        var expiredSecret = RefreshTokenSecret.Create();
        await SeedRefreshTokenAsync(database, userId, expiredSecret, DateTimeOffset.UtcNow.AddMinutes(-5));

        using var expired = await SendWithCookieAsync(client, RefreshPath, expiredSecret);
        var expiredProblem = await ReadProblemAsync(expired);

        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal("RefreshExpired", expiredProblem.Code);
        Assert.Equal(string.Empty, GetRefreshCookie(expired));
    }

    /// <summary>
    /// Logout individual (204, revoca SOLO el token presentado) y logout global
    /// (<c>?all=true</c>, 204 y revoca todos los tokens del usuario).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Logout_IndividualAndAllDevices_RevokeOnlyExpectedTokens(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var userId = await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        var (firstAccessToken, firstCookie) = await LoginAsync(client, AdminEmail, Password);
        var (secondAccessToken, secondCookie) = await LoginAsync(client, AdminEmail, Password);

        using var individual = await SendWithCookieAsync(client, LogoutPath, firstCookie, firstAccessToken);
        Assert.Equal(HttpStatusCode.NoContent, individual.StatusCode);
        Assert.Equal(string.Empty, GetRefreshCookie(individual));

        var afterIndividual = await ReadRefreshTokensAsync(database, userId);
        var firstHash = RefreshTokenSecret.Hash(firstCookie);
        var secondHash = RefreshTokenSecret.Hash(secondCookie);

        Assert.Equal(
            "UserLoggedOut",
            afterIndividual.Single(token => token.TokenHash == firstHash).RevokedReason);
        Assert.Null(afterIndividual.Single(token => token.TokenHash == secondHash).RevokedAt);

        using var all = await SendWithCookieAsync(
            client,
            LogoutPath + "?all=true",
            secondCookie,
            secondAccessToken);

        Assert.Equal(HttpStatusCode.NoContent, all.StatusCode);
        Assert.Equal(string.Empty, GetRefreshCookie(all));

        var afterAll = await ReadRefreshTokensAsync(database, userId);
        Assert.NotEmpty(afterAll);
        Assert.All(afterAll, token => Assert.NotNull(token.RevokedAt));
    }

    /// <summary>
    /// Un usuario sin pertenencia (<c>TenantId = null</c>) no obtiene tokens: login 403
    /// <c>NoActiveMembership</c>.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Login_UserWithoutTenant_Returns403NoActiveMembership(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, NoTenantEmail, tenantId: null);
        var client = database.Factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(LoginRequest(NoTenantEmail, Password));
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("NoActiveMembership", problem.Code);
        Assert.Empty(SetCookieHeaders(response));
    }

    /// <summary>
    /// Tarea 4.2: aislamiento multi-tenant. El claim <c>tenant_id</c> del access token y el
    /// <c>TenantId</c> del refresh token pertenecen SIEMPRE a la identidad autenticada; una cabecera
    /// <c>X-Tenant-Slug</c> de otra organización es rechazada por el guard (403) sin rotar la cookie,
    /// y un campo extra <c>tenant-id</c>/<c>tenantId</c> en el cuerpo de login se ignora.
    /// </summary>
    /// <remarks>
    /// DESVIACIÓN documentada (002): <see cref="User"/> expone <c>TenantId</c> (no
    /// <c>OrganizationId</c>), así que <see cref="TenantModelConvention"/> NO filtra <c>Users</c> y
    /// la búsqueda de login ocurre sin contexto de organización (design §3). Por eso este test NO
    /// afirma que un query filter oculte al usuario de A; en su lugar verifica que
    /// <see cref="EfUserRepository.FindByEmailAsync"/> no normaliza la entrada —lo hace el handler
    /// de login antes de consultar— y que las credenciales de B jamás producen un token con el
    /// tenant de A.
    /// </remarks>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task TenantIsolation_TokensAndLoginBody_NeverEscapeAuthenticatedTenant(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var userA = await SeedUserAsync(database, TenantAEmail, TenantA);
        var userB = await SeedUserAsync(database, TenantBEmail, TenantB);
        var client = database.Factory.CreateClient(CookieLessClient);

        // Cada login emite el tenant de SU usuario (payload JWT decodificado sin validar firma).
        var (accessTokenA, cookieA) = await LoginAsync(client, TenantAEmail, Password);
        var (accessTokenB, _) = await LoginAsync(client, TenantBEmail, Password);

        // T6 (D4/F-02): el claim sale de la MEMBERSHIP en BD. La org del seed A tiene id estable
        // (backfill de la migración); la org ad-hoc de B recibe un id generado al provisionarla
        // en el fixture. El invariante de aislamiento es claim == organización de la membership
        // de CADA usuario y que sean DISTINTAS (el valor "22222222-…" ya no es la autoridad).
        var membershipOrgA = await ReadMembershipOrganizationIdAsync(database, userA);
        var membershipOrgB = await ReadMembershipOrganizationIdAsync(database, userB);
        Assert.NotEqual(membershipOrgA, membershipOrgB);
        Assert.Equal(membershipOrgA, ReadTenantClaim(accessTokenA));
        Assert.Equal(membershipOrgB, ReadTenantClaim(accessTokenB));

        // El refresh token de A persiste el tenant de A.
        var tokensA = await ReadRefreshTokensAsync(database, userA);
        Assert.Equal(membershipOrgA, Assert.Single(tokensA).TenantId);

        // Cabecera de B con cookie de A: el guard cortocircuita con 403 ANTES del endpoint y NO
        // rota la cookie (el refresh token de A sigue sin revocar).
        using var blocked = await SendWithCookieAsync(client, RefreshPath, cookieA, tenantSlug: "tenant-b");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Null(GetRefreshCookie(blocked));
        Assert.Null(Assert.Single(await ReadRefreshTokensAsync(database, userA)).RevokedAt);

        // Sin la cabecera, la MISMA cookie sigue siendo usable y el token renovado conserva el tenant A.
        using var refreshed = await SendWithCookieAsync(client, RefreshPath, cookieA);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(membershipOrgA, ReadTenantClaim(await ReadAccessTokenAsync(refreshed)));

        // Un campo extra del cliente en el cuerpo (kebab o camel) se ignora: manda el tenant del usuario.
        using var extraKebab = await client.SendAsync(
            LoginRequest(TenantAEmail, Password, "tenant-id", membershipOrgB.ToString("D")));
        Assert.Equal(HttpStatusCode.OK, extraKebab.StatusCode);
        Assert.Equal(membershipOrgA, ReadTenantClaim(await ReadAccessTokenAsync(extraKebab)));

        using var extraCamel = await client.SendAsync(
            LoginRequest(TenantAEmail, Password, "tenantId", membershipOrgB.ToString("D")));
        Assert.Equal(HttpStatusCode.OK, extraCamel.StatusCode);
        Assert.Equal(membershipOrgA, ReadTenantClaim(await ReadAccessTokenAsync(extraCamel)));

        // Búsqueda por email: exacta y ya normalizada; B resuelve a B y nunca a A.
        using var scope = database.Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();

        var foundA = await users.FindByEmailAsync(TenantAEmail);
        Assert.NotNull(foundA);

        var foundB = await users.FindByEmailAsync(TenantBEmail);
        Assert.NotNull(foundB);

        // El repositorio NO normaliza (lo hace el handler antes de consultar): una variante con
        // espacio inicial no encuentra a A. NO se compara aquí una variante en mayúsculas porque
        // la colación por defecto de SQL Server es case-insensitive (y no es objeto de este test).
        Assert.Null(await users.FindByEmailAsync(" " + TenantAEmail));

        // Credenciales inválidas de B no emiten ningún token (ni con tenant A ni con B).
        using var invalidB = await client.SendAsync(LoginRequest(TenantBEmail, "Wrong123!"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidB.StatusCode);
        Assert.Empty(SetCookieHeaders(invalidB));
    }

    // ---------- 8.2: bloqueantes de esquema (CO-004/CO-006/CO-010) ----------

    /// <summary>
    /// CO-004: carrera de refresh sobre la MISMA cookie. La revocación condicional (token de
    /// concurrencia <c>RefreshToken.Version</c>) garantiza UN único 200: el perdedor obtiene
    /// 401 <c>TokenReused</c>, nunca dos cadenas ni un 500 de concurrencia.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Refresh_Race_ProducesSingleWinner(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        var (_, cookie) = await LoginAsync(client, AdminEmail, Password);

        var first = SendWithCookieAsync(client, RefreshPath, cookie);
        var second = SendWithCookieAsync(client, RefreshPath, cookie);
        await Task.WhenAll(first, second);

        using var responseA = first.Result;
        using var responseB = second.Result;
        var statuses = new[] { responseA.StatusCode, responseB.StatusCode };
        var problems = new[]
        {
            await ReadProblemAsync(responseA),
            await ReadProblemAsync(responseB),
        };

        // Un único 200; el otro es 401 TokenReused (gane o pierda la carrera, o reuso posterior).
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Unauthorized));
        Assert.Single(problems, problem => problem.Code == "TokenReused");

        // El ganador emitió exactamente un token nuevo (la escritura condicional es atómica).
        var tokens = await ReadRefreshTokensAsync(database, (await ReadUserIdsAsync(database)).Single());
        Assert.Equal(2, tokens.Count);
    }

    /// <summary>
    /// SEC-RES-001 (8.10): carrera logout individual ↔ refresh sobre el MISMO refresh token. El
    /// logout puede perder la escritura condicional (CO-004); con la corrección el handler
    /// re-lee el token y termina IDEMPOTENTE en 204 (nunca 500), y el refresh nunca devuelve 5xx.
    /// Varias rondas muestrean entrelazados distintos de la carrera en cada motor real.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Logout_Race_WithRefresh_DoesNotReturn500(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        for (var round = 0; round < 5; round++)
        {
            var (accessToken, cookie) = await LoginAsync(client, AdminEmail, Password);
            var originalHash = RefreshTokenSecret.Hash(cookie);

            var logout = SendWithCookieAsync(client, LogoutPath, cookie, accessToken);
            var refresh = SendWithCookieAsync(client, RefreshPath, cookie);
            await Task.WhenAll(logout, refresh);

            using var logoutResponse = logout.Result;
            using var refreshResponse = refresh.Result;

            // SEC-RES-001: NUNCA un 5xx; el logout es 204 idempotente gane o pierda la carrera.
            Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
            Assert.True(
                refreshResponse.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized,
                $"Refresh inesperado en la ronda {round}: {(int)refreshResponse.StatusCode}");
            Assert.True(
                (int)refreshResponse.StatusCode < 500 && (int)logoutResponse.StatusCode < 500,
                "La carrera logout ↔ refresh no debe producir 5xx");

            var userId = Assert.Single(await ReadUserIdsAsync(database));
            var tokens = await ReadRefreshTokensAsync(database, userId);
            var original = Assert.Single(tokens, token => token.TokenHash == originalHash);

            // El token de la ronda siempre queda revocado (por quien gane).
            Assert.NotNull(original.RevokedAt);

            if (refreshResponse.StatusCode == HttpStatusCode.OK)
            {
                // El refresh ganó: rotó el original (motivo "Rotated") y creó exactamente UN hijo.
                Assert.Equal("Rotated", original.RevokedReason);
                var child = Assert.Single(tokens, token => token.PreviousTokenHash == originalHash);
                // GAP-T1 (8.12): el logout INDIVIDUAL no toca rotaciones ajenas: el hijo de la
                // rotación sigue ACTIVO tras el 204 del logout.
                Assert.Null(child.RevokedAt);
            }
            else
            {
                // El logout ganó: el refresh obtiene 401 TokenReused. Solo se afirma el token de
                // la ronda (revocado por el logout): la rotación perdida de CO-004 devuelve
                // TokenReused SIN cascada y el logout individual no debe tocar otras sesiones.
                var problem = await ReadProblemAsync(refreshResponse);
                Assert.Equal("TokenReused", problem.Code);
                Assert.Equal("UserLoggedOut", original.RevokedReason);
            }
        }
    }

    /// <summary>
    /// SEC-RES-001 (8.10): carrera logout-all ↔ refresh. El logout-all reintenta con
    /// <c>RevokeAllForUserAsync</c> fresco; si reporta éxito (204) NO puede quedar el token nuevo
    /// de la rotación activo, y ninguno de los dos lados devuelve 5xx.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task LogoutAll_Race_WithRefresh_DoesNotReturn500(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        for (var round = 0; round < 3; round++)
        {
            var (accessToken, cookie) = await LoginAsync(client, AdminEmail, Password);
            var originalHash = RefreshTokenSecret.Hash(cookie);

            var logoutAll = SendWithCookieAsync(client, LogoutPath + "?all=true", cookie, accessToken);
            var refresh = SendWithCookieAsync(client, RefreshPath, cookie);
            await Task.WhenAll(logoutAll, refresh);

            using var logoutAllResponse = logoutAll.Result;
            using var refreshResponse = refresh.Result;

            // SEC-RES-001: NUNCA un 5xx en ninguno de los dos lados.
            Assert.Equal(HttpStatusCode.NoContent, logoutAllResponse.StatusCode);
            Assert.True(
                refreshResponse.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized,
                $"Refresh inesperado en la ronda {round}: {(int)refreshResponse.StatusCode}");

            var userId = Assert.Single(await ReadUserIdsAsync(database));
            var tokens = await ReadRefreshTokensAsync(database, userId);
            var original = Assert.Single(tokens, token => token.TokenHash == originalHash);
            Assert.NotNull(original.RevokedAt);

            // TOCTOU-1 (8.12): tras un logout-all que reporta 204 NO queda NINGÚN refresh token
            // activo del usuario, incluido un hijo de rotación cuyo INSERT se confirma después
            // del último save del logout (verificación post-guardado en el handler).
            Assert.All(tokens, token => Assert.NotNull(token.RevokedAt));

            if (refreshResponse.StatusCode == HttpStatusCode.OK)
            {
                // El refresh ganó y creó UN hijo: el logout-all que reportó 204 NO puede
                // dejarlo activo (reintento con re-lectura/RevokeAll fresco + verificación
                // post-guardado de TOCTOU-1).
                Assert.Equal("Rotated", original.RevokedReason);
                var child = Assert.Single(tokens, token => token.PreviousTokenHash == originalHash);
                Assert.NotNull(child.RevokedAt);
            }
            else
            {
                // El logout-all ganó: el refresh obtiene 401 TokenReused con cascada completa.
                var problem = await ReadProblemAsync(refreshResponse);
                Assert.Equal("TokenReused", problem.Code);
            }
        }
    }

    /// <summary>
    /// Tarea 1.3 (a) — R-1 PERDEDOR, determinista (sin carreras temporales, change
    /// `identity-refresh-atomic-rotation`): una rotación que llega TARDE ya no es ganable. Un
    /// contexto paralelo lee el token activo, lo revoca y prepara el hijo SIN guardar; después el
    /// endpoint de logout-all corre COMPLETO hasta su 204. Cuando el perdedor intenta confirmar,
    /// la escritura condicional (<c>RefreshToken.Version</c>) falla: el save DEBE lanzar
    /// <see cref="RefreshTokenConcurrencyException"/> (contrato del puerto, nunca un 500) y su
    /// INSERT del hijo no se confirma. Tras el 204: cero tokens activos y exactamente UN token
    /// persistido — el original, revocado por el logout-all.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task LogoutAll_Race_LosingRotationConfirmedAfterCommit_SaveThrowsAndZeroActive(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var userId = await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        var (accessToken, cookie) = await LoginAsync(client, AdminEmail, Password);
        var originalHash = RefreshTokenSecret.Hash(cookie);

        // Rotación perdedora: contexto PARALELO sobre la misma BD que revoca el token activo y
        // deja el hijo pendiente de confirmar (aplica Revoke SIN guardar).
        await using var raceScope = database.Factory.Services.CreateAsyncScope();
        var raceStore = raceScope.ServiceProvider.GetRequiredService<IRefreshTokenStore>();
        var raceClock = raceScope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var losingToken = await raceStore.FindByHashAsync(originalHash);
        Assert.NotNull(losingToken);
        losingToken!.Revoke("Rotated", raceClock);
        await raceStore.AddAsync(RefreshToken.Create(
            losingToken.UserId,
            losingToken.TenantId,
            RefreshTokenSecret.Hash(RefreshTokenSecret.Create()),
            previousTokenHash: losingToken.TokenHash,
            expiresAt: raceClock.UtcNow.AddDays(7),
            raceClock));

        // El logout-all gana la carrera: 204 completo ANTES del save del perdedor.
        using var logoutAll = await SendWithCookieAsync(client, LogoutPath + "?all=true", cookie, accessToken);
        Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);

        // El hijo del perdedor ya no existe en estado ganable: la escritura condicional falla y
        // el almacén traduce la víctima al contrato del puerto; el INSERT queda sin confirmar.
        await Assert.ThrowsAsync<RefreshTokenConcurrencyException>(() => raceStore.SaveChangesAsync());

        // Tras el 204: 0 tokens activos y exactamente 1 token persistido (el original, revocado
        // por el logout-all; la revocación "Rotated" del perdedor tampoco se confirmó).
        var tokens = await ReadRefreshTokensAsync(database, userId);
        var persisted = Assert.Single(tokens);
        Assert.Equal(originalHash, persisted.TokenHash);
        Assert.NotNull(persisted.RevokedAt);
        Assert.Equal("LogoutAllDevices", persisted.RevokedReason);
    }

    /// <summary>
    /// Tarea 1.3 (b) — R-1 GANADOR, determinista: la rotación confirma su hijo ANTES del
    /// logout-all (revocación del padre + INSERT del hijo en un único commit, con la rotación
    /// atómica). El logout-all debe revocar también al hijo: tras el 204 quedan cero tokens
    /// activos del usuario, hijo incluido.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task LogoutAll_Race_WinningRotationChildConfirmedBeforeLogout_AllRevokesChild(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var userId = await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        var (accessToken, cookie) = await LoginAsync(client, AdminEmail, Password);
        var originalHash = RefreshTokenSecret.Hash(cookie);

        // Rotación ganadora confirmada: contexto paralelo revoca el original y guarda el hijo
        // en el MISMO commit (equivalente exacto del SaveChanges atómico del handler).
        await using var raceScope = database.Factory.Services.CreateAsyncScope();
        var raceStore = raceScope.ServiceProvider.GetRequiredService<IRefreshTokenStore>();
        var raceClock = raceScope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var winningToken = await raceStore.FindByHashAsync(originalHash);
        Assert.NotNull(winningToken);
        winningToken!.Revoke("Rotated", raceClock);
        await raceStore.AddAsync(RefreshToken.Create(
            winningToken.UserId,
            winningToken.TenantId,
            RefreshTokenSecret.Hash(RefreshTokenSecret.Create()),
            previousTokenHash: winningToken.TokenHash,
            expiresAt: raceClock.UtcNow.AddDays(7),
            raceClock));
        await raceStore.SaveChangesAsync();

        // El logout-all llega después: re-lee los activos (el hijo) y los revoca.
        using var logoutAll = await SendWithCookieAsync(client, LogoutPath + "?all=true", cookie, accessToken);
        Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);

        var tokens = await ReadRefreshTokensAsync(database, userId);
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, token => Assert.NotNull(token.RevokedAt));

        // El hijo de la rotación está persistido Y revocado: cero sesiones activas.
        var child = Assert.Single(tokens, token => token.PreviousTokenHash == originalHash);
        Assert.Equal("LogoutAllDevices", child.RevokedReason);
        Assert.NotNull(child.RevokedAt);
    }

    /// <summary>
    /// CO-006: el índice único GLOBAL de email rechaza un duplicado aunque el <c>TenantId</c>
    /// sea distinto o NULL (hueco que dejaba el índice compuesto).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DuplicateEmail_IsRejectedAcrossTenants(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, AdminEmail, TenantA);

        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();
        var hasher = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();

        db.Users.Add(User.Create(
            Email.Create(AdminEmail).Value,
            PasswordHash.CreateFromHash(hasher.Hash(Password)),
            clock).Value);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>CO-010: la FK impide persistir un refresh token cuyo usuario no existe.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task RefreshToken_UnknownUser_IsRejected(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        db.RefreshTokens.Add(RefreshToken.Create(
            UserId.From(Guid.NewGuid()), // sin fila en Users
            TenantA,
            RefreshTokenSecret.Hash(RefreshTokenSecret.Create()),
            previousTokenHash: null,
            DateTimeOffset.UtcNow.AddDays(7),
            clock));

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>
    /// US-1 (spec 003) en motores REALES: provisioning anónimo 201 SIN Location, y la carrera
    /// de slug la arbitra el índice único (el segundo POST con el MISMO slug ⇒ 409 SlugTaken
    /// genérico, jamás 500 — H13/F-05).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Provision_DuplicateSlug_Returns201Then409(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var client = database.Factory.CreateClient(CookieLessClient);

        var first = await client.PostAsync("/api/v1/organizations", new StringContent(
            "{\"organization-name\":\"Acme Soporte\",\"slug\":\"acme\",\"admin-email\":\"ana@acme.test\",\"admin-password\":\"S3gura!2026\"}",
            System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Null(first.Headers.Location);

        var second = await client.PostAsync("/api/v1/organizations", new StringContent(
            "{\"organization-name\":\"Otra distinta\",\"slug\":\"acme\",\"admin-email\":\"otra@otra.test\",\"admin-password\":\"S3gura!2026\"}",
            System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var body = await second.Content.ReadAsStringAsync();
        Assert.Contains("SlugTaken", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Otra distinta", body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// US-5/US-7 (spec 003) en motores REALES: el directorio de A nunca contiene filas de B y un
    /// PATCH de A sobre un id de B responde 404 UserNotFound (no filtra existencias).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Users_CrossTenant_ListIsolated_AndPatchOtherOrganization_Returns404(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        // Org B real vía provisioning (US-1) + su admin invitando a un usuario B.
        var orgB = await client.PostAsync("/api/v1/organizations", new StringContent(
            "{\"organization-name\":\"Otra Org\",\"slug\":\"otra-org\",\"admin-email\":\"adminB@otra.test\",\"admin-password\":\"S3gura!2026\"}",
            System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, orgB.StatusCode);

        var loginB = await client.PostAsync("/api/v1/auth/login", JsonContent.Create(
            new { email = "adminB@otra.test", password = "S3gura!2026" }));
        Assert.Equal(HttpStatusCode.OK, loginB.StatusCode);
        var adminBToken = await ReadAccessTokenAsync(loginB);

        var inviteB = await AuthenticatedPostAsync(client, adminBToken, "/api/v1/users",
            "{\"email\":\"userB@otra.test\",\"role\":\"Agent\",\"initial-password\":\"Temporal9$\"}");
        Assert.Equal(HttpStatusCode.Created, inviteB.StatusCode);
        using var inviteDocument = JsonDocument.Parse(await inviteB.Content.ReadAsStringAsync());
        var userBId = inviteDocument.RootElement.GetProperty("id").GetGuid();

        var adminAToken = await ReadAccessTokenAsync(
            await client.SendAsync(LoginRequest(AdminEmail, Password)));

        // Directorio de A: SOLO el admin de A (ninguna fila de B escapa al filtro).
        var listA = await AuthenticatedGetAsync(client, adminAToken, "/api/v1/users");
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        using var listDocument = JsonDocument.Parse(await listA.Content.ReadAsStringAsync());
        var emailsA = listDocument.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("email").GetString()).ToList();
        Assert.Contains(AdminEmail, emailsA);
        Assert.DoesNotContain("userB@otra.test", emailsA);
        Assert.DoesNotContain("adminB@otra.test", emailsA);

        // PATCH de A sobre el id de B ⇒ 404 (no revela existencia).
        using var patchResponse = await AuthenticatedPatchAsync(client, adminAToken, $"/api/v1/users/{userBId}",
            "{\"status\":\"deactivated\"}");

        Assert.Equal(HttpStatusCode.NotFound, patchResponse.StatusCode);
        var problem = await patchResponse.Content.ReadAsStringAsync();
        Assert.Contains("UserNotFound", problem, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> AuthenticatedPatchAsync(
        HttpClient client, string accessToken, string path, string jsonBody)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, path)
        {
            Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    /// <summary>POST autenticado con cuerpo kebab-case (helper local del fichero dual).</summary>
    private static async Task<HttpResponseMessage> AuthenticatedPostAsync(
        HttpClient client, string accessToken, string path, string jsonBody)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> AuthenticatedGetAsync(
        HttpClient client, string accessToken, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    /// <summary>
    /// CO-011 (tarea 8.5): una cabecera User-Agent forzada (>512) no produce 500 en login ni en
    /// refresh contra el VARCHAR(512) real de cada motor; se persiste truncada a 512 en origen.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task LoginAndRefresh_OverlongUserAgent_SucceedWithTruncatedStorage(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var userId = await SeedUserAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        using var loginRequest = LoginRequest(AdminEmail, Password);
        loginRequest.Headers.TryAddWithoutValidation("User-Agent", new string('x', 600));
        using var login = await client.SendAsync(loginRequest);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = GetRefreshCookie(login);
        Assert.False(string.IsNullOrWhiteSpace(cookie));

        using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, RefreshPath);
        refreshRequest.Headers.TryAddWithoutValidation(
            "Cookie", $"{AuthEndpoints.RefreshTokenCookieName}={cookie}");
        refreshRequest.Headers.TryAddWithoutValidation("User-Agent", new string('y', 600));
        using var refreshed = await client.SendAsync(refreshRequest);

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        var tokens = await ReadRefreshTokensAsync(database, userId);
        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.True(
            token.UserAgent?.Length <= AuthEndpoints.MaxUserAgentLength,
            $"UserAgent truncado: {token.UserAgent?.Length}"));
        Assert.Equal(512, tokens[0].UserAgent!.Length);
    }

    private static async Task<List<Guid>> ReadUserIdsAsync(DualDatabase database)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        return await db.Users.Select(user => user.Id.Value).ToListAsync();
    }

    // ---------- Infraestructura de base de datos por ejecución ----------

    /// <summary>
    /// Base de datos aislada por ejecución: cadena del entorno con el nombre de base de datos
    /// sustituido, migración aplicada al crear y <c>EnsureDeletedAsync</c> al liberar.
    /// </summary>
    /// <summary>
    /// INTERNAL (T6): reutilizado por <see cref="TenancyNegativeDualDatabaseTests"/> para no
    /// duplicar la infraestructura de BD por ejecución (cadena del entorno, Migrate, EnsureDeleted).
    /// </summary>
    internal sealed class DualDatabase : IAsyncDisposable
    {
        private DualDatabase(FixedfyApiFactory factory, string databaseName)
        {
            Factory = factory;
            DatabaseName = databaseName;
        }

        public FixedfyApiFactory Factory { get; }

        public string DatabaseName { get; }

        public static async Task<DualDatabase> CreateAsync(
            string provider,
            string connectionVariable,
            IReadOnlyDictionary<string, string?>? overrides = null,
            Action<IServiceCollection>? configureTestServices = null)
        {
            var configuredConnectionString = Environment.GetEnvironmentVariable(connectionVariable);
            if (string.IsNullOrWhiteSpace(configuredConnectionString))
            {
                throw new InvalidOperationException(
                    $"Prueba pendiente: requiere un {provider} alcanzable y {connectionVariable} definida " +
                    "(service containers de CI). Excluir con --filter \"Requires!=docker\".");
            }

            var databaseName = "fixedfy_auth_" + Guid.NewGuid().ToString("N");
            var connectionString = WithDatabaseName(provider, configuredConnectionString, databaseName);
            var factory = new FixedfyApiFactory(
                TestSettings(provider, connectionString, overrides),
                configureTestServices: configureTestServices);

            try
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.MigrateAsync();
            }
            catch
            {
                // Limpieza best-effort si la migración falló: el error original es el relevante.
                await DeleteDatabaseQuietlyAsync(factory);
                factory.Dispose();
                throw;
            }

            return new DualDatabase(factory, databaseName);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var scope = Factory.Services.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.EnsureDeletedAsync();
            }
            finally
            {
                Factory.Dispose();
            }
        }

        private static async Task DeleteDatabaseQuietlyAsync(FixedfyApiFactory factory)
        {
            try
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.EnsureDeletedAsync();
            }
            catch (Exception)
            {
                // Best effort: el service container es efímero y el fallo original manda.
            }
        }
    }

    private static Dictionary<string, string?> TestSettings(
        string provider,
        string connectionString,
        IReadOnlyDictionary<string, string?>? overrides)
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-auth-dual-db-tests");
        Directory.CreateDirectory(directory);

        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = provider,
            ["ConnectionStrings:Database"] = connectionString,
            ["Database:Seed"] = "false",
            // PEM único por ejecución: emisión y validación comparten la misma clave.
            ["Jwt:SigningKeyPath"] = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pem"),
            // Hash rápido y determinista en tests: mismos parámetros en seed y verificación.
            ["Argon2:MemoryKb"] = "8192",
            ["Argon2:Iterations"] = "2",
            ["Argon2:Parallelism"] = "1",
            // El rate limit solo se activa en su caso concreto (429).
            ["Auth:RateLimitLoginMax"] = "100",
        };

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        return settings;
    }

    /// <summary>
    /// Sustituye SOLO el nombre de base de datos respetando la sintaxis de cada motor
    /// (<c>Database</c> en Npgsql, <c>Initial Catalog</c> en SQL Server).
    /// </summary>
    private static string WithDatabaseName(string provider, string connectionString, string databaseName)
    {
        if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
        {
            return new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName }
                .ConnectionString;
        }

        if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            return new SqlConnectionStringBuilder(connectionString) { InitialCatalog = databaseName }
                .ConnectionString;
        }

        throw new InvalidOperationException($"Proveedor de pruebas no soportado: '{provider}'.");
    }

    // ---------- Semilla ----------

    private static async Task<Guid> SeedUserAsync(
        DualDatabase database,
        string email,
        Guid? tenantId,
        string password = Password)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<FixedfyDbContext>();
        var hasher = services.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        // Ola 2 (H4/D4): el usuario no lleva tenant; la membership de abajo es la única fuente.
        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(hasher.Hash(password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        // Spec 003 (D4): el login resuelve el tenant EXCLUSIVAMENTE desde la Membership activa.
        // La semilla crea la membership Active del usuario en su organización (el backfill de la
        // migración deja la organización del seed con id estable; para tenants ad-hoc la crea).
        if (tenantId is { } organizationId)
        {
            var organization = await db.Organizations
                .Include(o => o.Memberships)
                .FirstOrDefaultAsync(o => o.Id == OrganizationId.From(organizationId));

            if (organization is null)
            {
                organization = Organization.Provision(
                    "Seed Tenant", $"tenant-{organizationId.ToString("N")[..8]}", null, clock).Value;
                db.Organizations.Add(organization);
            }

            var addResult = organization.AddMembership(
                user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock);
            Assert.True(addResult.IsSuccess, addResult.Error.Description);
            await db.SaveChangesAsync();
        }

        return user.Id.Value;
    }

    private static async Task SeedRefreshTokenAsync(
        DualDatabase database,
        Guid userId,
        string secret,
        DateTimeOffset expiresAt)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<FixedfyDbContext>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        db.RefreshTokens.Add(RefreshToken.Create(
            UserId.From(userId),
            TenantA,
            RefreshTokenSecret.Hash(secret),
            previousTokenHash: null,
            expiresAt,
            clock));

        await db.SaveChangesAsync();
    }

    private static async Task<List<RefreshToken>> ReadRefreshTokensAsync(DualDatabase database, Guid userId)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        var tokens = await db.RefreshTokens.ToListAsync();
        return tokens.Where(token => token.UserId.Value == userId).ToList();
    }

    /// <summary>
    /// T6: organización de la membership del usuario, leída POR LA RUTA DE PLATAFORMA
    /// (<c>IMembershipResolver</c>, exenta del filtro global H1): la misma fuente que el producto
    /// usa para derivar el tenant del token (D4/F-02).
    /// </summary>
    private static async Task<Guid> ReadMembershipOrganizationIdAsync(DualDatabase database, Guid userId)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IMembershipResolver>();
        var snapshot = await resolver.ResolveAsync(UserId.From(userId));

        Assert.NotNull(snapshot);
        return snapshot!.OrganizationId;
    }

    // ---------- Helpers HTTP ----------

    private static HttpRequestMessage LoginRequest(
        string email,
        string password,
        string? extraPropertyName = null,
        string? extraPropertyValue = null)
    {
        var body = new Dictionary<string, string>
        {
            ["email"] = email,
            ["password"] = password,
        };

        if (extraPropertyName is not null)
        {
            body[extraPropertyName] = extraPropertyValue ?? string.Empty;
        }

        return new HttpRequestMessage(HttpMethod.Post, LoginPath)
        {
            Content = JsonContent.Create(body),
        };
    }

    private static async Task<(string AccessToken, string RefreshCookie)> LoginAsync(
        HttpClient client,
        string email,
        string password)
    {
        using var response = await client.SendAsync(LoginRequest(email, password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var accessToken = await ReadAccessTokenAsync(response);
        var cookie = GetRefreshCookie(response);

        Assert.False(string.IsNullOrWhiteSpace(cookie));
        return (accessToken, cookie!);
    }

    private static async Task<string> ReadAccessTokenAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    private static Task<HttpResponseMessage> SendWithCookieAsync(
        HttpClient client,
        string path,
        string refreshCookie,
        string? accessToken = null,
        string? tenantSlug = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation(
            "Cookie",
            $"{AuthEndpoints.RefreshTokenCookieName}={refreshCookie}");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (tenantSlug is not null)
        {
            request.Headers.TryAddWithoutValidation(TenantSlugHeader, tenantSlug);
        }

        return client.SendAsync(request);
    }

    private static IEnumerable<string> SetCookieHeaders(HttpResponseMessage response)
        => response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    /// <summary>Valor de la cookie <c>refreshToken</c> o cadena vacía si el servidor la está borrando.</summary>
    private static string? GetRefreshCookie(HttpResponseMessage response)
    {
        foreach (var header in SetCookieHeaders(response))
        {
            var firstSegment = header.Split(';', 2)[0];
            var prefix = AuthEndpoints.RefreshTokenCookieName + "=";
            if (firstSegment.StartsWith(prefix, StringComparison.Ordinal))
            {
                return firstSegment[prefix.Length..];
            }
        }

        return null;
    }

    private static void AssertRefreshCookieIsHardened(string setCookie)
    {
        Assert.Contains("refreshToken=", setCookie, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<AuthProblem> ReadProblemAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        var detail = root.TryGetProperty("detail", out var detailElement) ? detailElement.GetString() : null;
        var retryAfter = root.TryGetProperty("retry-after-seconds", out var retryElement)
            ? retryElement.GetInt32()
            : (int?)null;

        return new AuthProblem(code, detail, retryAfter, root.Clone());
    }

    // ---------- Helpers JWT ----------

    /// <summary>Decodifica el payload base64url del JWT (sin validar la firma, que no hace falta aquí).</summary>
    private static JsonElement ReadJwtPayload(string accessToken)
    {
        var segments = accessToken.Split('.');
        Assert.Equal(3, segments.Length);

        var payload = segments[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');

        using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
        return document.RootElement.Clone();
    }

    private static Guid ReadTenantClaim(string accessToken)
    {
        var payload = ReadJwtPayload(accessToken);
        var raw = payload.GetProperty(AuthEndpoints.TenantIdClaim).GetString();
        return Guid.Parse(raw!);
    }

    private sealed record AuthProblem(string? Code, string? Detail, int? RetryAfterSeconds, JsonElement Root);
}
