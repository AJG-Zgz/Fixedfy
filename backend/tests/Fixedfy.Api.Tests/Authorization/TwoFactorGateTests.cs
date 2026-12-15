using System.Net;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fixedfy.Api.Tests.Authorization;

/// <summary>
/// Gate de 2FA OBLIGATORIA (spec 004, D1/D7/H-03/H-12, matriz S-01) sobre el host REAL:
/// <list type="bullet">
/// <item>Un TenantAdmin activo sin 2FA queda bloqueado en las políticas de permiso (/users) y en
/// las "solo autenticadas"; un Agent nunca se bloquea por este gate.</item>
/// <item>Matriz de exenciones: /me/2fa/*, /me/export y DELETE /me exentas SOLO del gate de 2FA
/// (el de contraseña sigue operando); /me/change-password, /auth/refresh y /auth/logout exentas de
/// AMBOS gates (S-01: sin deadlock).</item>
/// <item>Precedencia D7: con password pendiente, el 403 es PasswordChangeRequired aunque el gate
/// de 2FA también deniegue.</item>
/// <item>El flag se resuelve por BD EN CADA PETICIÓN: desactivar 2FA vuelve a bloquear al
/// instante (H-04: sin caché).</item>
/// </list>
/// El flag D8 se fuerza a true en todos estos tests (Development lo pone false en
/// appsettings.Development.json para el quickstart).
/// </summary>
public sealed class TwoFactorGateTests
{
    private const string UsersPath = "/api/v1/users";
    private const string ExportPath = "/api/v1/me/export";
    private const string DeleteMePath = "/api/v1/me";
    private const string SetupPath = "/api/v1/me/2fa/setup";
    private const string ActivatePath = "/api/v1/me/2fa/activate";
    private const string ChangePasswordPath = "/api/v1/me/change-password";
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";

    private const string AgentEmail = "agente@fixedfy.test";

    private static readonly IReadOnlyDictionary<string, string?> EnforceGate =
        new Dictionary<string, string?> { ["Identity:TwoFactor:EnforceForTenantAdmin"] = "true" };

    // ------------------------------------------------------------------ H-12: políticas de permiso

    [Fact]
    public async Task Users_AdminWithoutTwoFactor_Returns403TwoFactorRequired()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("TwoFactorRequired", code);
    }

    [Fact]
    public async Task Users_AdminWithTwoFactorEnabled_IsAllowed()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), accessToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Users_GateDisabledTwoFactorMidway_BlocksAgainAtOnce()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);

        var accessToken = await TwoFactorTestSupport.SessionTokenAsync(factory);
        using var allowed = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), accessToken));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        // Manipulación SOLO de pruebas (equivale a la baja del 2FA en BD): el gate se resuelve
        // POR PETICIÓN — la siguiente petición vuelve a bloquear sin caché (H-04).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            // Email es un VO: el predicado .Value no se traduce a SQL; se filtra en memoria.
            var users = await db.Users.ToListAsync();
            var user = Assert.Single(users, candidate => candidate.Email.Value == TwoFactorTestSupport.AdminEmail);
            db.Entry(user).Property("TwoFactorEnabled").CurrentValue = false;
            await db.SaveChangesAsync();
        }

        using var blocked = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(blocked);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("TwoFactorRequired", code);
    }

    [Fact]
    public async Task Users_AgentWithoutTwoFactor_IsNeverBlockedByGate()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(factory, AgentEmail, TwoFactorTestSupport.Password, Role.Agent);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail);

        // El gate SOLO aplica al TenantAdmin: el Agent accede con normalidad a un endpoint
        // "solo autenticado" exento de 2FA (export) sin tener 2FA.
        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, ExportPath), accessToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ------------------------------------------------------------------ matriz de exenciones (S-01)

    [Fact]
    public async Task Me2faSetup_AdminWithoutTwoFactor_IsExemptFromGate()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(factory);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client);

        // El admin sin 2FA DEBE poder enrolarse: setup y activate exentos del gate (y solo de él).
        using var setup = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        using var setupBody = JsonDocument.Parse(await setup.Content.ReadAsStringAsync());
        var secret = setupBody.RootElement.GetProperty("secret").GetString()!;

        using var activate = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath,
                $$"""{"code":{{Json(TestTotp.Compute(secret, DateTimeOffset.UtcNow))}}}"""), accessToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
    }

    [Fact]
    public async Task ChangePassword_AdminWithBothFlags_CompletesWithoutDeadlock()
    {
        // S-01 (flujo anti-deadlock, T5): admin invitado con password pendiente y 2FA sin activar.
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(
            factory, TwoFactorTestSupport.AdminEmail, "Temporal9$", Role.TenantAdmin, passwordChangeRequired: true);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(
            client, TwoFactorTestSupport.AdminEmail, "Temporal9$");

        // Paso 1: change-password exento de AMBOS gates → 204.
        using var change = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ChangePasswordPath,
                """{"current-password":"Temporal9$","new-password":"ClaveAgente9$"}"""), accessToken));
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        // Paso 2: setup exento del gate de 2FA (y de contraseña ya no pendiente) → 200.
        using var setup = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(SetupPath), accessToken));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        using var setupBody = JsonDocument.Parse(await setup.Content.ReadAsStringAsync());
        var secret = setupBody.RootElement.GetProperty("secret").GetString()!;

        // Paso 3: activar levanta el gate → /users operativo.
        using var activate = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(ActivatePath,
                $$"""{"code":{{Json(TestTotp.Compute(secret, DateTimeOffset.UtcNow))}}}"""), accessToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var sessionToken = await TwoFactorTestSupport.SessionTokenAsync(
            factory, TwoFactorTestSupport.AdminEmail, "ClaveAgente9$");
        using var users = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), sessionToken));
        Assert.Equal(HttpStatusCode.OK, users.StatusCode);
    }

    [Fact]
    public async Task ExportAndDeleteMe_WithPasswordPending_Return403PasswordChangeRequired()
    {
        // Matriz S-01: export y DELETE /me exentos SOLO del gate de 2FA — el de contraseña domina.
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(
            factory, AgentEmail, "Temporal9$", Role.Agent, passwordChangeRequired: true);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(client, AgentEmail, "Temporal9$");

        using var export = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, ExportPath), accessToken));
        var (exportStatus, exportCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(export);
        Assert.Equal(HttpStatusCode.Forbidden, exportStatus);
        Assert.Equal("PasswordChangeRequired", exportCode);

        using var delete = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Delete(DeleteMePath,
                $$"""{"password":{{Json("Temporal9$")}}}"""), accessToken));
        var (deleteStatus, deleteCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(delete);
        Assert.Equal(HttpStatusCode.Forbidden, deleteStatus);
        Assert.Equal("PasswordChangeRequired", deleteCode);
    }

    [Fact]
    public async Task Users_WithBothGatesActive_PasswordChangeRequiredDominates()
    {
        // Precedencia D7: password (4) &gt; 2FA (3) — un admin con ambos pendientes ve el motivo
        // de cambiar contraseña primero (el enrolamiento de 2FA no puede preceder a la contraseña).
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(
            factory, TwoFactorTestSupport.AdminEmail, "Temporal9$", Role.TenantAdmin, passwordChangeRequired: true);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, _) = await TwoFactorTestSupport.LoginAsync(
            client, TwoFactorTestSupport.AdminEmail, "Temporal9$");

        using var response = await client.SendAsync(TwoFactorTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, UsersPath), accessToken));

        var (status, code, _, _) = await TwoFactorTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("PasswordChangeRequired", code);
    }

    [Fact]
    public async Task RefreshAndLogout_AdminWithBothFlags_AreExemptFromBothGates()
    {
        using var factory = TwoFactorTestSupport.CreateFactory(EnforceGate);
        await TwoFactorTestSupport.SeedUserAsync(
            factory, TwoFactorTestSupport.AdminEmail, "Temporal9$", Role.TenantAdmin, passwordChangeRequired: true);
        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (accessToken, refreshCookie) = await TwoFactorTestSupport.LoginAsync(
            client, TwoFactorTestSupport.AdminEmail, "Temporal9$");

        // Salir/renovar sesión con password pendiente y sin 2FA NO puede quedar bloqueado (S-01).
        using var refresh = new HttpRequestMessage(HttpMethod.Post, RefreshPath);
        refresh.Headers.TryAddWithoutValidation("Cookie", $"refreshToken={refreshCookie}");
        using var refreshResponse = await client.SendAsync(refresh);
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);

        using var logout = TwoFactorTestSupport.Authenticated(
            TwoFactorTestSupport.Post(LogoutPath), accessToken);
        logout.Headers.TryAddWithoutValidation("Cookie", $"refreshToken={refreshCookie}");
        using var logoutResponse = await client.SendAsync(logout);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
    }

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
