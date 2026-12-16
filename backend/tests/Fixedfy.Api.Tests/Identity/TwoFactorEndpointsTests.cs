using System.Net;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Contrato HTTP de 2FA y privacidad (spec 004, US-1…US-8, tarea T5) sobre el host REAL con
/// SQLite en archivo. Cubre setup/activate (códigos una sola vez), login en dos pasos con
/// challenge (sesión completa + cookie), 401 uniforme del challenge, lock tras 5 fallos,
/// desactivación (admin obligado / agente libre), regeneración, export RGPD con descarga,
/// DELETE /me con el invariante de último admin, rate-limit smoke (429 + Retry-After),
/// kebab-case y paridad de mensajes ES/EN.
/// </summary>
public sealed class TwoFactorEndpointsTests
{
    private const string LoginPath = "/api/v1/auth/login";
    private const string VerifyPath = "/api/v1/auth/2fa/verify";
    private const string SetupPath = "/api/v1/me/2fa/setup";
    private const string ActivatePath = "/api/v1/me/2fa/activate";
    private const string RegeneratePath = "/api/v1/me/2fa/recovery-codes/regenerate";
    private const string DisablePath = "/api/v1/me/2fa/disable";
    private const string ExportPath = "/api/v1/me/export";
    private const string DeleteMePath = "/api/v1/me";

    private const string AgentEmail = "agente@fixedfy.test";

    // ------------------------------------------------------------------ US-1: setup + activate

    [Fact]
    public async Task Setup_FreshUser_Returns200WithSecretAndOtpauthUri()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        var secret = root.GetProperty("secret").GetString();
        var otpauthUri = root.GetProperty("otpauth-uri").GetString();

        Assert.False(string.IsNullOrWhiteSpace(secret));
        Assert.False(string.IsNullOrWhiteSpace(otpauthUri));
        Assert.StartsWith("otpauth://totp/", otpauthUri!);
        Assert.Contains($"secret={secret}", otpauthUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Setup_WhenAlreadyEnabled_Returns409TwoFactorAlreadyEnabled()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory);
        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("TwoFactorAlreadyEnabled", code);
    }

    [Fact]
    public async Task Activate_WithCorrectCode_EnablesTwoFactorAndReturnsTenCodes()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var setup = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));
        string secret;
        using (var setupDocument = JsonDocument.Parse(await setup.Content.ReadAsStringAsync()))
        {
            secret = setupDocument.RootElement.GetProperty("secret").GetString()!;
        }

        var code = TestTotp.Compute(secret, DateTimeOffset.UtcNow);
        using var activate = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath, $$"""{"code":{{Json(code)}}}"""), accessToken));

        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        using var document = JsonDocument.Parse(await activate.Content.ReadAsStringAsync());
        var codes = document.RootElement.GetProperty("recovery-codes");
        Assert.Equal(10, codes.GetArrayLength());

        // El 2FA quedó activado: un login nuevo exige el challenge (cuerpo reducido).
        using var login = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json(TwoFactorTestSupport.AdminEmail)}},"password":{{Json(TwoFactorTestSupport.Password)}}}"""));
        using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.True(loginBody.RootElement.GetProperty("two-factor-required").GetBoolean());
    }

    [Fact]
    public async Task Activate_WithoutPendingEnrollment_Returns409TwoFactorNotPending()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath, """{"code":"123456"}"""), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("TwoFactorNotPending", code);
    }

    [Fact]
    public async Task Activate_WithWrongCode_Returns400TwoFactorCodeInvalid()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        _ = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath, """{"code":"000000"}"""), accessToken));

        var (status, code, detail, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("TwoFactorCodeInvalid", code);
        Assert.Equal("El código de verificación no es válido", detail);
    }

    [Fact]
    public async Task Activate_WithEmptyCode_Returns400ValidationFailed()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath, """{"code":""}"""), accessToken));

        var (status, code, _, body) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(body.TryGetProperty("errors", out _));
    }

    // ------------------------------------------------------------------ US-4: regeneración

    [Fact]
    public async Task Regenerate_WithValidCode_ReturnsNewBlockAndInvalidatesOldOne()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var (oldCodes, _) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory);
        var totp = TestTotp.Compute(await TwoFactorTestSupport.SecretOfAsync(
            factory, TwoFactorTestSupport.AdminEmail), DateTimeOffset.UtcNow);

        using var regenerate = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(RegeneratePath, $$"""{"code":{{Json(totp)}}}"""), accessToken));

        Assert.Equal(HttpStatusCode.OK, regenerate.StatusCode);
        using var document = JsonDocument.Parse(await regenerate.Content.ReadAsStringAsync());
        var newCodes = document.RootElement.GetProperty("recovery-codes")
            .EnumerateArray().Select(element => element.GetString()!).ToList();
        Assert.Equal(10, newCodes.Count);

        // El bloque ANTERIOR quedó inválido: un verify con un código viejo falla (400)
        // y el bloque NUEVO sigue operando contra el mismo challenge.
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        using var oldAttempt = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath,
            $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(oldCodes[0])}}}"""));
        Assert.Equal(HttpStatusCode.BadRequest, oldAttempt.StatusCode);

        using var newAttempt = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath,
            $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(newCodes[0])}}}"""));
        Assert.Equal(HttpStatusCode.OK, newAttempt.StatusCode);
    }

    [Fact]
    public async Task Regenerate_WhenNotEnabled_Returns409TwoFactorNotEnabled()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(RegeneratePath, """{"code":"123456"}"""), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("TwoFactorNotEnabled", code);
    }

    // ------------------------------------------------------------------ US-2: login en dos pasos

    [Fact]
    public async Task Login_WithTwoFactorEnabled_ReturnsChallengeWithoutTokensOrCookie()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, expiresIn) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        // Sin Set-Cookie y sin tokens en el cuerpo (H-05); TTL del contrato: 300 s.
        Assert.False(string.IsNullOrWhiteSpace(challenge));
        Assert.Equal(300, expiresIn);
    }

    [Fact]
    public async Task Login_WithoutTwoFactor_ReturnsNormalBodyWithTwoFactorRequiredFalse()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);

        using var response = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json(TwoFactorTestSupport.AdminEmail)}},"password":{{Json(TwoFactorTestSupport.Password)}}}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.False(root.GetProperty("two-factor-required").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("access-token").GetString()));
        Assert.NotNull(TwoFactorTestSupport.GetRefreshCookie(response));
    }

    [Fact]
    public async Task Verify_WithCorrectCode_ReturnsFullSessionWithRefreshCookie()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var (_, secret) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);
        var code = TestTotp.Compute(secret, DateTimeOffset.UtcNow);

        using var response = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(code)}}}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("access-token").GetString()));
        Assert.False(root.GetProperty("two-factor-required").GetBoolean());

        // Cookie httpOnly de refresh con el path de auth (contrato 002/003, mismo que login normal).
        var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join(";", values)
            : string.Empty;
        Assert.Contains("refreshToken=", setCookies, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", setCookies, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Verify_WithConsumedOrUnknownToken_ReturnsIdentical401()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var (_, secret) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);
        var code = TestTotp.Compute(secret, DateTimeOffset.UtcNow);

        // Primer uso: éxito. El challenge queda CONSUMIDO (un solo uso).
        using var first = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(code)}}}"""));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // Reuso del token ya consumido Y token desconocido: el MISMO 401 uniforme (sin oráculo).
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
    }

    [Fact]
    public async Task Verify_WithExpiredChallenge_Returns401TokenInvalid()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        // Manipulación SOLO de pruebas: el challenge expira en BD entre login y verify (S-11).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();
            var user = await db.Users.Include(user => user.TwoFactorChallenges).SingleAsync();
            var stored = Assert.Single(user.TwoFactorChallenges);
            db.Entry(stored).Property("ExpiresAt").CurrentValue = clock.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }

        using var response = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"123456"}"""));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("TwoFactorTokenInvalid", code);
    }

    [Fact]
    public async Task Verify_WithRecoveryCode_IssuesSession()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var (codes, _) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        // Un código de recuperación es un segundo factor alternativo del verify (S-05).
        using var response = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(codes[0])}}}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(
            document.RootElement.GetProperty("access-token").GetString()));
    }

    [Fact]
    public async Task Verify_FiveWrongCodes_LocksChallengeAndNewLoginRecovers()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var (_, secret) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);

        // 5 códigos erróneos sobre el mismo challenge → 403 TwoFactorLocked.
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

        // El challenge bloqueado ya no se puede usar ni con el código correcto.
        var correctCode = TestTotp.Compute(secret, DateTimeOffset.UtcNow);
        using var lockedTry = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(correctCode)}}}"""));
        Assert.Equal(HttpStatusCode.Forbidden, lockedTry.StatusCode);

        // Re-login: NUEVO challenge (regla §6-1: máx. uno activo; el bloqueado se sustituye).
        var (newChallenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);
        Assert.NotEqual(challenge, newChallenge);

        using var recovered = await client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(newChallenge)}},"code":{{Json(correctCode)}}}"""));
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    // ------------------------------------------------------------------ US-5: desactivación

    [Fact]
    public async Task Disable_NonAdminWithPasswordAndCode_Returns204AndStopsRequiring2fa()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        var (_, _) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory, AgentEmail);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory, AgentEmail);
        var code = TestTotp.Compute(
            await TwoFactorTestSupport.SecretOfAsync(factory, AgentEmail), DateTimeOffset.UtcNow);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(DisablePath,
                $$"""{"password":{{Json(TwoFactorTestSupport.Password)}},"code":{{Json(code)}}}"""),
            accessToken));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        // Tras desactivar, el login vuelve a emitir sesión directa (two-factor-required: false).
        using var login = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json(AgentEmail)}},"password":{{Json(TwoFactorTestSupport.Password)}}}"""));
        using var document = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.GetProperty("two-factor-required").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("access-token").GetString()));
    }

    [Fact]
    public async Task Disable_ActiveAdmin_Returns409TwoFactorMandatory()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory);
        var code = TestTotp.Compute(
            await TwoFactorTestSupport.SecretOfAsync(
                factory, TwoFactorTestSupport.AdminEmail), DateTimeOffset.UtcNow);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(DisablePath,
                $$"""{"password":{{Json(TwoFactorTestSupport.Password)}},"code":{{Json(code)}}}"""),
            accessToken));

        var (status, problemCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("TwoFactorMandatory", problemCode);
    }

    [Fact]
    public async Task Disable_WithWrongPassword_Returns401InvalidCredentials()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory, AgentEmail);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory, AgentEmail);
        var code = TestTotp.Compute(
            await TwoFactorTestSupport.SecretOfAsync(factory, AgentEmail), DateTimeOffset.UtcNow);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(DisablePath,
                $$"""{"password":"Wrong1234!","code":{{Json(code)}}}"""), accessToken));

        var (status, problemCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("InvalidCredentials", problemCode);
    }

    // ------------------------------------------------------------------ US-6: export RGPD

    [Fact]
    public async Task Export_AuthenticatedUser_ReturnsAttachmentWithContentDisposition()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, ExportPath), accessToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Content.Headers.TryGetValues("Content-Disposition", out var dispositions));
        var disposition = Assert.Single(dispositions);
        Assert.StartsWith("attachment; filename=fixedfy-data-", disposition, StringComparison.Ordinal);
        Assert.EndsWith(".json", disposition, StringComparison.Ordinal);

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        // Auto-contención: perfil propio, 2FA sin secretos, memberships, sesiones y auditoría.
        Assert.True(root.TryGetProperty("profile", out var profile));
        Assert.Equal(AgentEmail, profile.GetProperty("email").GetString());
        Assert.True(root.TryGetProperty("two-factor", out var twoFactor));
        Assert.True(twoFactor.TryGetProperty("enabled", out _));
        Assert.True(root.TryGetProperty("memberships", out _));
        Assert.True(root.TryGetProperty("sessions", out _));
        Assert.True(root.TryGetProperty("audit-entries", out _));
    }

    // ------------------------------------------------------------------ US-7: DELETE /me

    [Fact]
    public async Task DeleteMe_NonAdminUser_Returns204AndAnonymizesAccount()
    {
        // El invariante de la raíz Organization exige OTRO admin activo en la org: se siembra
        // un admin de control para que el Agent (no-admin) pueda borrar su cuenta.
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath,
                $$"""{"password":{{Json(TwoFactorTestSupport.Password)}}}"""), accessToken));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        // Anonimizado: el login posterior con las credenciales antiguas es 401 uniforme.
        using var login = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json(AgentEmail)}},"password":{{Json(TwoFactorTestSupport.Password)}}}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task DeleteMe_LastActiveAdmin_Returns422LastActiveAdminAndKeepsAccount()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath,
                $$"""{"password":{{Json(TwoFactorTestSupport.Password)}}}"""), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("LastActiveAdmin", code);

        // La cuenta sigue operativa: el admin puede iniciar sesión (nada se mutó ante el 422).
        using var login = await client.SendAsync(TwoFactorTestSupport.Post(
            LoginPath, $$"""{"email":{{Json(TwoFactorTestSupport.AdminEmail)}},"password":{{Json(TwoFactorTestSupport.Password)}}}"""));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task DeleteMe_WithWrongPassword_Returns401AndKeepsAccount()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath, """{"password":"Wrong1234!"}"""), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("InvalidCredentials", code);
    }

    // ------------------------------------------------------------------ rate-limit smoke (H-15)

    [Fact]
    public async Task Setup_ExceedingRateLimit_Returns429WithRetryAfterHeader()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(new Dictionary<string, string?>
        {
            ["Auth:RateLimitTwoFactorSetupMax"] = "1",
        });
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var first = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));
        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(second);

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("RateLimitExceeded", code);
        Assert.True(second.Headers.TryGetValues("Retry-After", out var retry));
        Assert.True(int.Parse(Assert.Single(retry)) > 0);
    }

    [Fact]
    public async Task DeleteMe_ExceedingRateLimit_Returns429WithRetryAfter()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(new Dictionary<string, string?>
        {
            ["Auth:RateLimitDeleteAccountMax"] = "1",
        });
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail);

        // El primer intento falla por contraseña (consume partición); el segundo es 429.
        using var first = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath, """{"password":"Wrong1234!"}"""), accessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);

        using var second = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath,
                $$"""{"password":{{Json(TwoFactorTestSupport.Password)}}}"""), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(second);
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("RateLimitExceeded", code);
        Assert.True(second.Headers.TryGetValues("Retry-After", out _));
    }

    // ------------------------------------------------------------------ i18n ES/EN (H-12)

    [Fact]
    public async Task Verify_TwofaProblemDetail_IsLocalizedEsAndEn()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        _ = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));

        using var spanish = await client.SendAsync(WithLanguage(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath, """{"code":"000000"}"""), accessToken), "es-ES"));
        var (esStatus, esCode, esDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(spanish);

        using var english = await client.SendAsync(WithLanguage(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath, """{"code":"000001"}"""), accessToken), "en"));
        var (enStatus, enCode, enDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(english);

        Assert.Equal(HttpStatusCode.BadRequest, esStatus);
        Assert.Equal(HttpStatusCode.BadRequest, enStatus);
        Assert.Equal("TwoFactorCodeInvalid", esCode);
        Assert.Equal("TwoFactorCodeInvalid", enCode);
        Assert.Equal("El código de verificación no es válido", esDetail);
        Assert.Equal("The verification code is not valid", enDetail);
    }

    [Fact]
    public async Task Verify_TwofaGateProblemDetail_IsLocalizedEsAndEn()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(new Dictionary<string, string?>
        {
            ["Identity:TwoFactor:EnforceForTenantAdmin"] = "true",
        });
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var spanish = await client.SendAsync(WithLanguage(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/users"), accessToken), "es-ES"));
        var (_, _, esDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(spanish);

        using var english = await client.SendAsync(WithLanguage(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/users"), accessToken), "en"));
        var (_, _, enDetail, _) = await TwoFactorTestSupport.ReadProblemAsync(english);

        Assert.Equal(HttpStatusCode.Forbidden, spanish.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, english.StatusCode);
        Assert.Equal(
            "La autenticación en dos pasos es obligatoria para tu rol. Actívala para continuar",
            esDetail);
        Assert.Equal(
            "Two-factor authentication is mandatory for your role. Enable it to continue",
            enDetail);
    }

    // ------------------------------------------------------------------ helpers

    private static HttpRequestMessage WithLanguage(HttpRequestMessage request, string language)
    {
        request.Headers.TryAddWithoutValidation("Accept-Language", language);
        return request;
    }

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);
}
