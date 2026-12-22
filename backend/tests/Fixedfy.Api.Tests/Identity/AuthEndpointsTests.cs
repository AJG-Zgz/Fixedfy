using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Contrato HTTP de autenticación (spec 002, tareas 3.1–3.3) sobre el host REAL, con SQLite en
/// archivo temporal y sin Docker/Testcontainers. Cubre login, lockout, rate limit, refresh rotativo
/// y reuso, expiración, logout individual/global, i18n y protección del endpoint de logout.
/// </summary>
/// <remarks>
/// Cada test crea su propia base de datos (<c>Database:Provider=Sqlite</c>) y su propio PEM de firma
/// (<c>Jwt:SigningKeyPath</c>) en el directorio temporal. La clave se genera con el mismo
/// <c>RsaSigningKeyProvider</c> que usa el producto: emisión y validación comparten material.
/// </remarks>
public sealed class AuthEndpointsTests
{
    private const string LoginPath = "/api/v1/auth/login";
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";
    private const string Password = "Admin123!";
    private const string AdminEmail = "admin@fixedfy.test";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Login_ValidCredentials_Returns200AndSecureRefreshCookie()
    {
        using var factory = CreateFactory();
        await SeedUserAsync(factory);

        using var response = await factory.CreateClient(CookieLessClient).SendAsync(LoginRequest(AdminEmail, Password));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("access-token").GetString()));
        Assert.Equal(900, root.GetProperty("expires-in").GetInt32());

        // El refresh token NUNCA viaja en el cuerpo (solo cookie httpOnly).
        Assert.False(root.TryGetProperty("refresh-token", out _));
        Assert.False(root.TryGetProperty("refreshToken", out _));

        var setCookie = Assert.Single(SetCookieHeaders(response));
        Assert.Contains("refreshToken=", setCookie, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_WrongPasswordOrUnknownEmail_Returns401InvalidCredentialsWithSameDetail()
    {
        using var factory = CreateFactory();
        await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var wrongPassword = await client.SendAsync(LoginRequest(AdminEmail, "Wrong123!"));
        using var unknownEmail = await client.SendAsync(LoginRequest("missing@fixedfy.test", Password));

        var first = await ReadProblemAsync(wrongPassword);
        var second = await ReadProblemAsync(unknownEmail);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal("InvalidCredentials", first.Code);
        Assert.Equal(first.Code, second.Code);
        // Sin revelar si el email existe: mismo detail localizado (defecto español).
        Assert.Equal("Credenciales inválidas", first.Detail);
        Assert.Equal(first.Detail, second.Detail);
    }

    [Fact]
    public async Task Login_FiveFailedAttempts_Returns403AccountLocked()
    {
        using var factory = CreateFactory();
        await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        HttpResponseMessage? last = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            last?.Dispose();
            last = await client.SendAsync(LoginRequest(AdminEmail, "Wrong123!"));

            if (attempt < 5)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, last.StatusCode);
            }
        }

        using var response = last!;
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("AccountLocked", problem.Code);
        Assert.NotNull(problem.RetryAfterSeconds);
        Assert.True(problem.RetryAfterSeconds > 0);
    }

    [Fact]
    public async Task Login_InvalidBody_Returns400ValidationFailed_AndTextPlainReturns415()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient(CookieLessClient);

        using var invalidBody = new HttpRequestMessage(HttpMethod.Post, LoginPath)
        {
            Content = JsonContent.Create(new { }),
        };

        using var invalidResponse = await client.SendAsync(invalidBody);
        var problem = await ReadProblemAsync(invalidResponse);

        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Equal("application/problem+json", invalidResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal("ValidationFailed", problem.Code);
        Assert.True(problem.Root.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.True(errors.TryGetProperty("password", out _));

        using var wrongContentType = new HttpRequestMessage(HttpMethod.Post, LoginPath)
        {
            Content = new StringContent("email=admin@fixedfy.test&password=Admin123!", Encoding.UTF8, "text/plain"),
        };

        using var wrongContentTypeResponse = await client.SendAsync(wrongContentType);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongContentTypeResponse.StatusCode);
        Assert.Equal("application/problem+json", wrongContentTypeResponse.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Login_RateLimitExceeded_Returns429WithRetryAfter()
    {
        using var factory = CreateFactory(new Dictionary<string, string?>
        {
            ["Auth:RateLimitLoginMax"] = "1",
        });
        await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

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

    [Fact]
    public async Task Refresh_Valid_RotatesCookie_AndReusesOldToken_Returns401TokenReused()
    {
        using var factory = CreateFactory();
        var userId = await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var (accessToken, firstCookie) = await LoginAsync(client, AdminEmail, Password);
        Assert.False(string.IsNullOrWhiteSpace(accessToken));

        using var rotated = await SendWithCookieAsync(client, RefreshPath, firstCookie);
        var rotatedCookie = GetRefreshCookie(rotated);

        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(rotatedCookie));
        Assert.NotEqual(firstCookie, rotatedCookie);

        using var reused = await SendWithCookieAsync(client, RefreshPath, firstCookie);
        var problem = await ReadProblemAsync(reused);

        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.Equal("TokenReused", problem.Code);
        Assert.Equal(string.Empty, GetRefreshCookie(reused));

        // Revocación en cascada: también el token recién rotado queda revocado.
        var tokens = await ReadRefreshTokensAsync(factory, userId);
        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.NotNull(token.RevokedAt));
    }

    [Fact]
    public async Task Refresh_ExpiredToken_Returns401RefreshExpired_AndMissingCookie_Returns401MissingRefreshToken()
    {
        using var factory = CreateFactory();
        var userId = await SeedUserAsync(factory);
        var expiredSecret = RefreshTokenSecret.Create();
        await SeedRefreshTokenAsync(factory, userId, expiredSecret, DateTimeOffset.UtcNow.AddMinutes(-5));

        var client = factory.CreateClient(CookieLessClient);

        using var expired = await SendWithCookieAsync(client, RefreshPath, expiredSecret);
        var expiredProblem = await ReadProblemAsync(expired);

        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal("RefreshExpired", expiredProblem.Code);
        Assert.Equal(string.Empty, GetRefreshCookie(expired));

        using var missing = await client.PostAsync(RefreshPath, content: null);
        var missingProblem = await ReadProblemAsync(missing);

        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("MissingRefreshToken", missingProblem.Code);
    }

    [Fact]
    public async Task Logout_Individual_Returns204RevokesTokenAndClearsCookie_AndAllDevicesRevokesEverything()
    {
        using var factory = CreateFactory();
        var userId = await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var (firstAccessToken, firstCookie) = await LoginAsync(client, AdminEmail, Password);
        var (secondAccessToken, secondCookie) = await LoginAsync(client, AdminEmail, Password);

        using var individual = await SendWithCookieAsync(client, LogoutPath, firstCookie, firstAccessToken);
        Assert.Equal(HttpStatusCode.NoContent, individual.StatusCode);
        Assert.Equal(string.Empty, GetRefreshCookie(individual));

        var afterIndividual = await ReadRefreshTokensAsync(factory, userId);
        var firstHash = RefreshTokenSecret.Hash(firstCookie);
        var secondHash = RefreshTokenSecret.Hash(secondCookie);

        Assert.Equal("UserLoggedOut", afterIndividual.Single(token => token.TokenHash == firstHash).RevokedReason);
        Assert.Null(afterIndividual.Single(token => token.TokenHash == secondHash).RevokedAt);

        using var all = await SendWithCookieAsync(client, LogoutPath + "?all=true", secondCookie, secondAccessToken);
        Assert.Equal(HttpStatusCode.NoContent, all.StatusCode);
        Assert.Equal(string.Empty, GetRefreshCookie(all));

        var afterAll = await ReadRefreshTokensAsync(factory, userId);
        Assert.NotEmpty(afterAll);
        Assert.All(afterAll, token => Assert.NotNull(token.RevokedAt));
    }

    [Theory]
    [InlineData("es", "Credenciales inválidas")]
    [InlineData("en", "Invalid credentials")]
    public async Task Login_InvalidCredentials_DetailIsLocalized(string acceptLanguage, string expectedDetail)
    {
        using var factory = CreateFactory();
        await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(LoginRequest(AdminEmail, "Wrong123!", acceptLanguage));
        var problem = await ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("InvalidCredentials", problem.Code);
        Assert.Equal(expectedDetail, problem.Detail);
    }

    [Fact]
    public async Task Logout_LoginAccessToken_Authorizes_AndAnonymousLogoutReturns401()
    {
        using var factory = CreateFactory();
        await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var (accessToken, cookie) = await LoginAsync(client, AdminEmail, Password);

        using var authorized = await SendWithCookieAsync(client, LogoutPath, cookie, accessToken);
        Assert.Equal(HttpStatusCode.NoContent, authorized.StatusCode);

        using var anonymous = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, LogoutPath));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("application/problem+json", anonymous.Content.Headers.ContentType?.MediaType);
    }

    // ---------- helpers ----------

    /// <summary>
    /// CO-011 (tarea 8.5): una cabecera User-Agent forzada (>512) no debe provocar un 500 por
    /// desbordamiento de la columna <c>RefreshTokens.UserAgent</c> ni en login ni en refresh;
    /// se persiste truncada a 512 en origen.
    /// </summary>
    [Fact]
    public async Task LoginAndRefresh_OverlongUserAgent_SucceedWithTruncatedStorage()
    {
        using var factory = CreateFactory();
        var userId = await SeedUserAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var loginRequest = LoginRequest(AdminEmail, Password);
        loginRequest.Headers.TryAddWithoutValidation("User-Agent", new string('x', 600));
        using var login = await client.SendAsync(loginRequest);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = GetRefreshCookie(login);
        Assert.False(string.IsNullOrWhiteSpace(cookie));

        var accessToken = (await ReadAccessTokenAsync(login))!;

        using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, RefreshPath);
        refreshRequest.Headers.TryAddWithoutValidation(
            "Cookie", $"{AuthEndpoints.RefreshTokenCookieName}={cookie}");
        refreshRequest.Headers.TryAddWithoutValidation("User-Agent", new string('y', 600));
        using var refreshed = await client.SendAsync(refreshRequest);

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        var tokens = await ReadRefreshTokensAsync(factory, userId);
        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.True(
            token.UserAgent?.Length <= AuthEndpoints.MaxUserAgentLength,
            $"UserAgent truncado: {token.UserAgent?.Length}"));
        Assert.Equal(512, tokens[0].UserAgent!.Length);
    }

    private static async Task<string> ReadAccessTokenAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    private static FixedfyApiFactory CreateFactory(IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-auth-tests");
        Directory.CreateDirectory(directory);

        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["ConnectionStrings:Database"] = $"Data Source={Path.Combine(directory, Guid.NewGuid().ToString("N") + ".db")}",
            ["Database:Seed"] = "false",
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

        return new FixedfyApiFactory(settings);
    }

    private static async Task<Guid> SeedUserAsync(
        FixedfyApiFactory factory,
        string email = AdminEmail,
        string password = Password)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        // D4 (spec 016, DB-002): el seeding de soporte corre fuera de cualquier request — sin
        // tenant en el contexto DI — así que usa su PROPIO contexto de semilla con el tenant que
        // siembra (patrón del DevSeedRunner; ver TestTenantSeed.CreateSeedContext).
        await using var db = TestTenantSeed.CreateSeedContext(services, TenantA);
        await db.Database.MigrateAsync();

        var hasher = services.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        // DB-001: la migración ya no siembra la organización test-tenant (id estable) — la
        // garantiza el helper compartido (los hosts de prueba corren con Database:Seed=false).
        await TestTenantSeed.EnsureTestTenantAsync(db, clock);

        // Ola 2 (H4/D4): el usuario no lleva tenant; la membership de abajo es la única fuente.
        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(hasher.Hash(password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        // Spec 003 (D4): el login resuelve el tenant EXCLUSIVAMENTE desde la Membership activa.
        // La semilla de pruebas crea la membership Active del usuario en la organización del seed
        // (el helper TestTenantSeed la deja con id estable; la migración ya no la siembra — DB-001).
        var organization = await db.Organizations
            .Include(organization => organization.Memberships)
            .SingleAsync(organization => organization.Id == OrganizationId.From(TenantA));

        var addResult = organization.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();

        return user.Id.Value;
    }

    private static async Task SeedRefreshTokenAsync(
        FixedfyApiFactory factory,
        Guid userId,
        string secret,
        DateTimeOffset expiresAt)
    {
        using var scope = factory.Services.CreateScope();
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

    private static async Task<List<RefreshToken>> ReadRefreshTokensAsync(FixedfyApiFactory factory, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        var tokens = await db.RefreshTokens.ToListAsync();
        return tokens.Where(token => token.UserId.Value == userId).ToList();
    }

    private static HttpRequestMessage LoginRequest(string email, string password, string? acceptLanguage = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, LoginPath)
        {
            Content = JsonContent.Create(new { email, password }),
        };

        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        return request;
    }

    private static async Task<(string AccessToken, string RefreshCookie)> LoginAsync(
        HttpClient client,
        string email,
        string password)
    {
        using var response = await client.SendAsync(LoginRequest(email, password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var accessToken = document.RootElement.GetProperty("access-token").GetString()!;
        var cookie = GetRefreshCookie(response);

        Assert.False(string.IsNullOrWhiteSpace(cookie));
        return (accessToken, cookie!);
    }

    private static Task<HttpResponseMessage> SendWithCookieAsync(
        HttpClient client,
        string path,
        string refreshCookie,
        string? accessToken = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation("Cookie", $"{AuthEndpoints.RefreshTokenCookieName}={refreshCookie}");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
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

    private sealed record AuthProblem(string? Code, string? Detail, int? RetryAfterSeconds, JsonElement Root);
}
