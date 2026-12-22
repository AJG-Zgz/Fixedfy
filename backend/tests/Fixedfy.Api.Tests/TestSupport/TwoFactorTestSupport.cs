using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Soporte de los tests HTTP de 2FA/privacidad (spec 004, T5): host real con SQLite en archivo,
/// seeding de usuarios con rol/membership configurables, login normal y con challenge, activación
/// de 2FA por la propia API (setup → TOTP calculado localmente → activate) y lectura de
/// ProblemDetails. Sin Docker ni Testcontainers (mismo patrón de AuthEndpointsTests).
/// </summary>
public static class TwoFactorTestSupport
{
    public const string AdminEmail = "admin@fixedfy.test";
    public const string Password = "Admin123!";

    public static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    /// <summary>
    /// Host de pruebas con rate-limits de auth/2FA relajados (los tests de 429 los ajustan
    /// explícitamente) y el flag del gate D8 por defecto según Development (false); los tests del
    /// gate lo fuerzan a true con overrides.
    /// </summary>
    /// <remarks>
    /// BE-05/T6: parámetro OPCIONAL <paramref name="configureTestServices"/> añadido aditivamente
    /// (los llamadores existentes no lo pasan y no cambian de comportamiento) para que los tests
    /// de retención instalen su decorador de carrera S-03 en el contenedor del host real.
    /// </remarks>
    public static FixedfyApiFactory CreateFactory(
        IReadOnlyDictionary<string, string?>? overrides = null,
        Action<IServiceCollection>? configureTestServices = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-2fa-tests");
        Directory.CreateDirectory(directory);

        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["ConnectionStrings:Database"] = $"Data Source={Path.Combine(directory, Guid.NewGuid().ToString("N") + ".db")}",
            ["Database:Seed"] = "false",
            ["Jwt:SigningKeyPath"] = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pem"),
            // Hash rápido y determinista (seed y verificación con los mismos parámetros).
            ["Argon2:MemoryKb"] = "8192",
            ["Argon2:Iterations"] = "2",
            ["Argon2:Parallelism"] = "1",
            // El rate limit solo se activa en su caso concreto (429).
            ["Auth:RateLimitLoginMax"] = "100",
            ["Auth:RateLimitTwoFactorSetupMax"] = "100",
            ["Auth:RateLimitTwoFactorActivateMax"] = "100",
            ["Auth:RateLimitTwoFactorRegenerateMax"] = "100",
            ["Auth:RateLimitTwoFactorDisableMax"] = "100",
            ["Auth:RateLimitVerifyIpCeilingPerMinute"] = "10000",
        };

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        return new FixedfyApiFactory(settings, configureTestServices: configureTestServices);
    }

    /// <summary>Seed de usuario con rol y membership configurable (patrón AuthEndpointsTests/T4).</summary>
    public static async Task<Guid> SeedUserAsync(
        FixedfyApiFactory factory,
        string email = AdminEmail,
        string password = Password,
        Role? role = null,
        bool passwordChangeRequired = false)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        // D4 (spec 016, DB-002): el seeding de soporte corre fuera de cualquier request — sin
        // tenant en el contexto DI — así que usa su PROPIO contexto de semilla con el tenant que
        // siembra (patrón del DevSeedRunner; ver TestTenantSeed.CreateSeedContext).
        await using var db = TestTenantSeed.CreateSeedContext(services, TenantA);
        await db.Database.MigrateAsync();

        var hasher = services.GetRequiredService<IPasswordHasher>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        // DB-001: la migración ya no siembra la organización test-tenant (id estable) — la
        // garantiza el helper compartido (los hosts de prueba corren con Database:Seed=false).
        await TestTenantSeed.EnsureTestTenantAsync(db, clock);

        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(hasher.Hash(password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var organization = await db.Organizations
            .Include(organization => organization.Memberships)
            .SingleAsync(organization => organization.Id == OrganizationId.From(TenantA));

        var addResult = organization.AddMembership(
            user.Id,
            role ?? Role.TenantAdmin,
            MembershipStatus.Active,
            passwordChangeRequired,
            clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();

        return user.Id.Value;
    }

    public static HttpRequestMessage Authenticated(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    public static HttpRequestMessage Post(string path, string? kebabJsonBody = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (kebabJsonBody is not null)
        {
            request.Content = new StringContent(kebabJsonBody, Encoding.UTF8, "application/json");
        }

        return request;
    }

    public static HttpRequestMessage Delete(string path, string? kebabJsonBody = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, path);
        if (kebabJsonBody is not null)
        {
            request.Content = new StringContent(kebabJsonBody, Encoding.UTF8, "application/json");
        }

        return request;
    }

    /// <summary>Login normal (sin 2FA): access token + cookie de refresh; falla si el servidor
    /// responde el cuerpo de challenge (el test debe cubrir ese flujo explícitamente).</summary>
    public static async Task<(string AccessToken, string RefreshCookie)> LoginAsync(
        HttpClient client,
        string email = AdminEmail,
        string password = Password)
    {
        using var response = await client.SendAsync(Post("/api/v1/auth/login", $$"""{"email":{{Json(email)}},"password":{{Json(password)}}}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(
            document.RootElement.TryGetProperty("two-factor-token", out _),
            "El login respondió un challenge de 2FA: el usuario tiene 2FA habilitada; usa LoginChallengeAsync.");

        var accessToken = document.RootElement.GetProperty("access-token").GetString()!;
        var cookie = GetRefreshCookie(response);
        Assert.False(string.IsNullOrWhiteSpace(cookie));
        return (accessToken, cookie!);
    }

    /// <summary>Primer paso del login con 2FA habilitada: challenge opaco sin tokens ni cookie.</summary>
    public static async Task<(string TwoFactorToken, int ExpiresIn)> LoginChallengeAsync(
        HttpClient client,
        string email = AdminEmail,
        string password = Password)
    {
        using var response = await client.SendAsync(Post("/api/v1/auth/login", $$"""{"email":{{Json(email)}},"password":{{Json(password)}}}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.True(root.GetProperty("two-factor-required").GetBoolean());
        Assert.False(root.TryGetProperty("access-token", out _));

        return (root.GetProperty("two-factor-token").GetString()!, root.GetProperty("expires-in").GetInt32());
    }

    /// <summary>
    /// Activa el 2FA de un usuario POR HTTP (setup → TOTP local → activate) y devuelve el bloque de
    /// códigos de recuperación en claro (mostrados una sola vez por el contrato) junto al secreto
    /// Base32 (para calcular más códigos TOTP en el mismo test, p. ej. al desactivar).
    /// </summary>
    public static async Task<(IReadOnlyList<string> RecoveryCodes, string Secret)> EnableTwoFactorAsync(
        FixedfyApiFactory factory,
        string email = AdminEmail,
        string password = Password)
    {
        var client = factory.CreateClient(CookieLessClient);
        var (accessToken, _) = await LoginAsync(client, email, password);

        using var setup = await client.SendAsync(Authenticated(Post("/api/v1/me/2fa/setup"), accessToken));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        string secret;
        using (var document = JsonDocument.Parse(await setup.Content.ReadAsStringAsync()))
        {
            secret = document.RootElement.GetProperty("secret").GetString()!;
        }

        var code = TestTotp.Compute(secret, DateTimeOffset.UtcNow);
        using var activate = await client.SendAsync(
            Authenticated(Post("/api/v1/me/2fa/activate", $$"""{"code":{{Json(code)}}}"""), accessToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        using var activated = JsonDocument.Parse(await activate.Content.ReadAsStringAsync());
        var codes = activated.RootElement.GetProperty("recovery-codes")
            .EnumerateArray()
            .Select(element => element.GetString()!)
            .ToList();

        return (codes, secret);
    }

    /// <summary>Lee un ProblemDetails: status, código corto, detail y cuerpo crudo (kebab-case).</summary>
    public static async Task<(HttpStatusCode Status, string? Code, string? Detail, JsonElement Body)>
        ReadProblemAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement.Clone();

        var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        var detail = root.TryGetProperty("detail", out var detailElement) ? detailElement.GetString() : null;

        return (response.StatusCode, code, detail, root);
    }

    /// <summary>Valor de la cookie <c>refreshToken</c> en la respuesta, o null si no hay.</summary>
    public static string? GetRefreshCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return null;
        }

        foreach (var header in values)
        {
            var firstSegment = header.Split(';', 2)[0];
            var prefix = "refreshToken=";
            if (firstSegment.StartsWith(prefix, StringComparison.Ordinal))
            {
                return firstSegment[prefix.Length..];
            }
        }

        return null;
    }

    /// <summary>Secreto Base32 vigente del usuario (pendiente o activo): solo pruebas, leyendo la
    /// cifra y descifrándola con el protector del host (mismo material que el producto).</summary>
    public static async Task<string> SecretOfAsync(FixedfyApiFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<FixedfyDbContext>();
        var protector = services.GetRequiredService<Fixedfy.Application.Identity.Ports.ISecretProtector>();

        // Email es un VO con converter: el predicado con .Value no se traduce a SQL; se filtra
        // en memoria (base de prueba, pocas filas por host).
        var users = await db.Users.ToListAsync();
        var user = Assert.Single(users, candidate => candidate.Email.Value == email);
        Assert.False(string.IsNullOrWhiteSpace(user.TwoFactorSecret?.Value));

        return protector.Unprotect(user.TwoFactorSecret.Value);
    }

    /// <summary>
    /// Sesión operativa de un usuario CON 2FA habilitada: login → challenge → verify (TOTP sobre el
    /// secreto vigente, leído de BD) → access token del cuerpo completo de sesión (H-05).
    /// </summary>
    public static async Task<string> SessionTokenAsync(
        FixedfyApiFactory factory,
        string email = AdminEmail,
        string password = Password)
    {
        var client = factory.CreateClient(CookieLessClient);
        var (challenge, _) = await LoginChallengeAsync(client, email, password);
        var secret = await SecretOfAsync(factory, email);

        using var response = await client.SendAsync(Post(
            "/api/v1/auth/2fa/verify",
            $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(TestTotp.Compute(secret, DateTimeOffset.UtcNow))}}}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
