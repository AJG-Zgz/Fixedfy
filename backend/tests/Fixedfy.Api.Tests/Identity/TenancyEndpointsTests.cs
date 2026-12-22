using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Contrato HTTP de tenancy (spec 003, US-1/US-5/US-6 + C-01/C-02/H6/H8) sobre el host REAL, con
/// SQLite en archivo temporal (patrón de <see cref="AuthEndpointsTests"/>) y flujos completos:
/// provisioning anónimo, gestión de usuarios por políticas, gate del primer cambio de contraseña
/// y revocación de refresh al completarlo. Los usuarios nuevos nacen SIEMPRE vía la API real
/// (POST /organizations y POST /users), nunca por seed directo salvo el admin del seed.
/// </summary>
public sealed class TenancyEndpointsTests
{
    private const string OrganizationsPath = "/api/v1/organizations";
    private const string UsersPath = "/api/v1/users";
    private const string ChangePasswordPath = "/api/v1/me/change-password";
    private const string LoginPath = "/api/v1/auth/login";
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string LogoutPath = "/api/v1/auth/logout";
    private const string FallbackDenyPath = "/__test-only/fallback-deny";

    private const string AdminEmail = "admin@fixedfy.test";
    private const string AdminPassword = "Admin123!";
    private static readonly string TenantSlug = DevSeedData.TenantSlug;
    private static readonly Guid TenantA = DevSeedData.TenantId;

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    // ---------- US-1: provisioning self-service ----------

    [Fact]
    public async Task Provision_ValidRequest_Returns201WithoutLocationAndKebabBody()
    {
        using var factory = CreateFactory();
        await MigrateAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.PostAsync(
            OrganizationsPath,
            ProvisionBody("Acme Soporte", "acme", "ana@acme.test", "S3gura!2026"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        // H10: SIN cabecera Location (la ruta GET /organizations/{id} no existe en MVP).
        Assert.Null(response.Headers.Location);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.NotEqual(Guid.Empty, root.GetProperty("id").GetGuid());
        Assert.Equal("Acme Soporte", root.GetProperty("name").GetString());
        Assert.Equal("acme", root.GetProperty("slug").GetString());
        Assert.True(root.TryGetProperty("created-at", out _));
    }

    /// <summary>US-1: 409 SlugTaken genérico — sin datos de la otra organización (ni nombre ni id).</summary>
    [Fact]
    public async Task Provision_DuplicateSlug_Returns409WithoutOtherOrganizationData()
    {
        using var factory = CreateFactory();
        await MigrateAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var first = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Acme Soporte", "acme", "ana@acme.test", "S3gura!2026"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstOrgId = (await ReadProblemOrBody(first)).RootElement.GetProperty("id").GetGuid().ToString();

        using var second = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Otra Organización Distinta", "acme", "otra@otra.test", "S3gura!2026"));

        var problem = await ReadProblemOrBody(second);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("SlugTaken", problem.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("Otra Organización Distinta", problem.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(firstOrgId, problem.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("api")]      // reservado (F-04)
    [InlineData("ACME")]     // mayúsculas: formato
    [InlineData("a")]        // demasiado corto
    public async Task Provision_InvalidSlug_Returns400InvalidSlug(string slug)
    {
        using var factory = CreateFactory();
        await MigrateAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Acme Soporte", slug, "ana@acme.test", "S3gura!2026"));

        var problem = await ReadProblemOrBody(response);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidSlug", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Provision_WeakPassword_Returns400WeakPassword()
    {
        using var factory = CreateFactory();
        await MigrateAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Acme Soporte", "acme", "ana@acme.test", "corta"));

        var problem = await ReadProblemOrBody(response);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("WeakPassword", problem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>US-1/F-05: los 409 TAMBIÉN consumen cuota — el seed cuenta (201) y, tras 4
    /// intentos con slug ocupado, la 6ª petición en total recibe 429 con Retry-After de la
    /// ventana de provisioning (3600s).</summary>
    [Fact]
    public async Task Provision_SlugTakenAttempts_ConsumeQuotaAndSixthReturns429()
    {
        using var factory = CreateFactory();
        await MigrateAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var seeded = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Acme Soporte", "acme", "ana@acme.test", "S3gura!2026"));
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);

        // El seed (201) TAMBIÉN consume cuota: 1 éxito + 4 rechazos = 5 intentos; la 6ª → 429.
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var response = await client.PostAsync(
                OrganizationsPath,
                ProvisionBody($"Intento {attempt}", "acme", $"intent{attempt}@otra.test", "S3gura!2026"));

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        using var fifth = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Quinto", "acme", "quinto@otra.test", "S3gura!2026"));

        Assert.Equal(HttpStatusCode.TooManyRequests, fifth.StatusCode);
        Assert.Equal("3600", fifth.Headers.RetryAfter?.ToString());
        var problem = await ReadProblemOrBody(fifth);
        Assert.Equal("RateLimitExceeded", problem.RootElement.GetProperty("code").GetString());
    }
    /// <summary>Regresión del bypass del fallback (T5): un body con content type no soportado
    /// debe producir el 415 natural, NO un challenge 401.</summary>
    [Fact]
    public async Task Provision_TextPlainBody_Returns415Not401()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.PostAsync(
            OrganizationsPath, new StringContent("{}", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    // ---------- US-5: gestión de usuarios por el Admin ----------

    [Fact]
    public async Task UsersList_Admin_Returns200WithTotalCountAndOwnUsersOnly()
    {
        using var factory = CreateFactory();
        var accessToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        // Un invitado propio (vía API real) para que el directorio tenga dos filas.
        using var invite = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("leo@fixedfy.test", "Agent", "Temporal9$"),
            }, accessToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);

        using var list = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), accessToken));

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.True(list.Headers.Contains("X-Total-Count"));
        Assert.Equal("2", list.Headers.GetValues("X-Total-Count").Single());

        using var document = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var emails = document.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("email").GetString()).ToList();
        Assert.Contains(AdminEmail, emails);
        Assert.Contains("leo@fixedfy.test", emails);
        var invitedItem = document.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("email").GetString() == "leo@fixedfy.test");
        Assert.Equal("invited", invitedItem.GetProperty("status").GetString());
        Assert.Equal("Agent", invitedItem.GetProperty("role").GetString());
        Assert.True(invitedItem.TryGetProperty("activated-at", out _));
    }

    [Fact]
    public async Task UsersInvite_Admin_Returns201WithLocationAndInvitedBody()
    {
        using var factory = CreateFactory();
        var accessToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("leo@fixedfy.test", "Agent", "Temporal9$"),
            }, accessToken));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var userId = root.GetProperty("id").GetGuid();
        Assert.Equal("leo@fixedfy.test", root.GetProperty("email").GetString());
        Assert.Equal("Agent", root.GetProperty("role").GetString());
        Assert.Equal("invited", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("password-change-required").GetBoolean());
        Assert.Contains(userId.ToString(), response.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>US-4/C-01: un Agent ACTIVO NO gestiona usuarios — 403 Forbidden en los tres endpoints
    /// (la política de permiso falla; el gate ya pasó porque su cambio de contraseña está completo).</summary>
    [Fact]
    public async Task UsersEndpoints_AgentRole_Returns403Forbidden()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        // Invita al agente (Invited), ACTIVA su membership y COMPLETA su primer cambio de
        // contraseña: solo entonces el gate deja de dominar y el 403 es el de la POLÍTICA.
        var agentId = await InviteAndReturnUserIdAsync(factory, client, adminToken, "agent@fixedfy.test");
        using var activate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{agentId}")
            {
                Content = PatchBody(status: "active"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var (_, _, agentFlag) = await LoginDetailedAsync(client, "agent@fixedfy.test", "Temporal9$");
        Assert.True(agentFlag);

        var (agentFirstToken, _, _) = await LoginDetailedAsync(client, "agent@fixedfy.test", "Temporal9$");
        using var complete = await client.SendAsync(
            Authenticated(ChangePasswordRequest("Temporal9$", "ClaveAgente9$"), agentFirstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);

        // Re-login con la contraseña nueva: ya sin gate y membership Active.
        var (agentToken, _, agentFlagAfter) = await LoginDetailedAsync(client, "agent@fixedfy.test", "ClaveAgente9$");
        Assert.False(agentFlagAfter);

        var requests = new[]
        {
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), agentToken),
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("nuevo@fixedfy.test", "Agent", "Temporal9$"),
            }, agentToken),
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{agentId}")
            {
                Content = PatchBody(status: "deactivated"),
            }, agentToken),
        };

        foreach (var request in requests)
        {
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var problem = await ReadProblemOrBody(response);
            Assert.Equal("Forbidden", problem.RootElement.GetProperty("code").GetString());
        }
    }

    /// <summary>US-7: target de OTRA organización ⇒ 404 (indistinguible de un id inexistente).</summary>
    [Fact]
    public async Task UsersPatch_CrossTenantTarget_Returns404IndistinguishableFromUnknown()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        // Organización B real (vía provisioning) con su propio usuario invitado.
        using var orgB = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Otra Org", "otra-org", "adminB@otra.test", "S3gura!2026"));
        Assert.Equal(HttpStatusCode.Created, orgB.StatusCode);
        var adminBToken = await LoginForTokenAsync(client, "adminB@otra.test", "S3gura!2026");
        using var inviteB = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("userB@otra.test", "Agent", "Temporal9$"),
            }, adminBToken));
        Assert.Equal(HttpStatusCode.Created, inviteB.StatusCode);
        var targetB = (await ReadProblemOrBody(inviteB)).RootElement.GetProperty("id").GetGuid();

        var unknown = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{Guid.NewGuid()}")
            {
                Content = JsonContent.Create(new { status = "deactivated" }),
            }, adminToken));
        var crossTenant = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{targetB}")
            {
                Content = JsonContent.Create(new { status = "deactivated" }),
            }, adminToken));

        foreach (var response in new[] { unknown, crossTenant })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var problem = await ReadProblemOrBody(response);
            Assert.Equal("UserNotFound", problem.RootElement.GetProperty("code").GetString());
        }

        // Indistinguibles: mismo código Y mismo detail localizado (no se filtran existencias).
        Assert.Equal(
            (await ReadProblemOrBody(unknown)).RootElement.GetProperty("detail").GetString(),
            (await ReadProblemOrBody(crossTenant)).RootElement.GetProperty("detail").GetString());

        // El listado de A nunca contiene filas de B (aislamiento US-7).
        using var listA = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), adminToken));
        using var listDocument = JsonDocument.Parse(await listA.Content.ReadAsStringAsync());
        var emailsA = listDocument.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("email").GetString()).ToList();
        Assert.DoesNotContain("userB@otra.test", emailsA);
        Assert.DoesNotContain("adminB@otra.test", emailsA);
    }

    [Fact]
    public async Task UsersPatch_SelfTarget_Returns409SelfManagement()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        var adminUserId = await SeedAdminUserIdAsync(factory);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{adminUserId}")
            {
                Content = JsonContent.Create(new { status = "deactivated" }),
            }, adminToken));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("SelfManagement", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task UsersPatch_NoFieldsProvided_Returns400ValidationFailed()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        var target = await SeedTargetUserIdAsync(factory, client, adminToken);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{target}")
            {
                Content = JsonContent.Create(new { }),
            }, adminToken));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("ValidationFailed", problem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>US-5: activar un Invited ⇒ 200 con el nuevo estado (minúsculas del contrato).</summary>
    [Fact]
    public async Task UsersPatch_ActivateInvitedMember_Returns200Active()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        var target = await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{target}")
            {
                Content = JsonContent.Create(new { status = "active" }),
            }, adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("active", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("Agent", document.RootElement.GetProperty("role").GetString());
    }

    /// <summary>F-06: pageSize por encima del techo se CLAMPEA (decisión: no rechazo).</summary>
    [Fact]
    public async Task UsersList_PageSizeAboveCeiling_IsClamped()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, $"{UsersPath}?page=1&pageSize=500"), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.GetArrayLength() <= 100);
    }

    [Fact]
    public async Task UsersList_InvalidPage_Returns400ValidationFailed()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, $"{UsersPath}?page=cero"), adminToken));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("ValidationFailed", problem.RootElement.GetProperty("code").GetString());
    }

    // ---------- US-6: gate del primer cambio de contraseña ----------

    [Fact]
    public async Task Login_InvitedUser_ReportsPasswordChangeRequired()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");

        var (accessToken, _, passwordChangeRequired) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        Assert.True(passwordChangeRequired);
        Assert.False(string.IsNullOrWhiteSpace(accessToken));
    }

    /// <summary>C-02 (H6): el TESTIGO REAL — GET /users con usuario Invited y token válido ⇒
    /// 403 PasswordChangeRequired (sin mock: endpoint de producto con política explícita).</summary>
    [Fact]
    public async Task Gate_InvitedUser_ProtectedEndpoint_Returns403PasswordChangeRequired()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (invitedToken, _, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), invitedToken));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("PasswordChangeRequired", problem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>US-6 completo: change-password 204 ⇒ desbloquea el acceso completo. El invitado
    /// es TenantAdmin, de modo que tras el cambio el mismo endpoint responde 200.</summary>
    [Fact]
    public async Task Gate_InvitedUser_CompletesFirstPasswordChange_UnlocksEndpoint()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var invite = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("admin2@fixedfy.test", "TenantAdmin", "Temporal9$"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);

        var (invitedToken, _, _) = await LoginDetailedAsync(client, "admin2@fixedfy.test", "Temporal9$");

        using var change = await client.SendAsync(
            Authenticated(ChangePasswordRequest("Temporal9$", "NuevaClave9$"), invitedToken));
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        using var after = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), invitedToken));
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task Refresh_InvitedUser_ReportsPasswordChangeRequired()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (_, refreshCookie, passwordChangeRequired) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");
        Assert.True(passwordChangeRequired);

        using var refreshed = await SendWithCookieAsync(client, RefreshPath, refreshCookie);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        using var document = JsonDocument.Parse(await refreshed.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.GetProperty("password-change-required").GetBoolean());
    }

    /// <summary>H6: logout es uno de los tres endpoints EXENTOS del gate.</summary>
    [Fact]
    public async Task Logout_InvitedUser_Allowed()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (invitedToken, refreshCookie, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        using var response = await SendWithCookieAsync(client, LogoutPath, refreshCookie, invitedToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // ---------- US-6: errores y revocación del change-password ----------

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_Returns401WithoutLockout()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (invitedToken, _, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        using var response = await client.SendAsync(
            Authenticated(ChangePasswordRequest("WrongPass1!", "NuevaClave9$"), invitedToken));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("InvalidCredentials", problem.RootElement.GetProperty("code").GetString());

        // El lockout de 002 NO aplica: el usuario sigue pudiendo autenticarse.
        var (retryToken, _, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");
        Assert.False(string.IsNullOrWhiteSpace(retryToken));
    }

    [Fact]
    public async Task ChangePassword_WeakNewPassword_Returns400WeakPassword()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (invitedToken, _, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        using var response = await client.SendAsync(
            Authenticated(ChangePasswordRequest("Temporal9$", "corta"), invitedToken));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("WeakPassword", problem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>F-07: 6 intentos en un minuto ⇒ 429 con Retry-After de 60s (doble partición).</summary>
    [Fact]
    public async Task ChangePassword_SixAttemptsPerMinute_Returns429WithRetryAfter()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (invitedToken, _, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var attemptResponse = await client.SendAsync(
                Authenticated(ChangePasswordRequest("WrongPass1!", "NuevaClave9$"), invitedToken));
            Assert.Equal(HttpStatusCode.Unauthorized, attemptResponse.StatusCode);
        }

        using var sixth = await client.SendAsync(
            Authenticated(ChangePasswordRequest("WrongPass1!", "NuevaClave9$"), invitedToken));

        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        Assert.Equal("60", sixth.Headers.RetryAfter?.ToString());
        var problem = await ReadProblemOrBody(sixth);
        Assert.Equal("RateLimitExceeded", problem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>US-6/D2: el cambio revoca los refresh tokens del usuario — el token anterior a la
    /// petición ya no rota (401) con el flujo REAL de cookies del factory.</summary>
    [Fact]
    public async Task ChangePassword_RevokesPreviousRefreshToken()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test");
        var (invitedToken, refreshCookie, _) = await LoginDetailedAsync(client, "leo@fixedfy.test", "Temporal9$");

        using var change = await client.SendAsync(
            Authenticated(ChangePasswordRequest("Temporal9$", "NuevaClave9$"), invitedToken));
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        using var refreshed = await SendWithCookieAsync(client, RefreshPath, refreshCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshed.StatusCode);
        // El token viejo fue revocado en cascada por el cambio de contraseña: presentarlo de
        // nuevo es REUSO (contrato 002) ⇒ 401 TokenReused, nunca una sesión nueva.
        var problem = await ReadProblemOrBody(refreshed);
        Assert.Equal("TokenReused", problem.RootElement.GetProperty("code").GetString());
    }

    // ---------- C-01: negación por defecto estructural ----------

    /// <summary>C-01 (H6): endpoint autenticado SIN política explícita (el testigo REAL del seam)
    /// ⇒ 403 incluso con token válido y membership activa.</summary>
    [Fact]
    public async Task FallbackDeny_AuthenticatedUserWithoutExplicitPolicy_Returns403()
    {
        using var factory = CreateFactory(enableTestFaultEndpoint: true);
        var accessToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, FallbackDenyPath), accessToken));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await ReadProblemOrBody(response);
        Assert.Equal("Forbidden", problem.RootElement.GetProperty("code").GetString());
    }

    // ---------- H8: guard X-Tenant-Slug con tokens REALES ----------

    /// <summary>US-3: el token real AHORA emite tenant_slug (T4): la cabecera correcta pasa.</summary>
    [Fact]
    public async Task TenantGuard_ValidHeader_AllowsOperation()
    {
        using var factory = CreateFactory();
        var accessToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(Authenticated(
            WithHeader(new HttpRequestMessage(HttpMethod.Get, UsersPath), "X-Tenant-Slug", TenantSlug), accessToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TenantGuard_MismatchedHeader_Returns403WithoutData()
    {
        using var factory = CreateFactory();
        var accessToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(Authenticated(
            WithHeader(new HttpRequestMessage(HttpMethod.Get, UsersPath), "X-Tenant-Slug", "otra-organizacion"), accessToken));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.TryGetProperty("email", out _));
    }

    // ---------- helpers ----------

    private static FixedfyApiFactory CreateFactory(bool enableTestFaultEndpoint = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-tenancy-tests");
        Directory.CreateDirectory(directory);

        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["ConnectionStrings:Database"] = $"Data Source={Path.Combine(directory, Guid.NewGuid().ToString("N") + ".db")}",
            ["Database:Seed"] = "false",
            ["Jwt:SigningKeyPath"] = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pem"),
            ["Argon2:MemoryKb"] = "8192",
            ["Argon2:Iterations"] = "2",
            ["Argon2:Parallelism"] = "1",
            ["Auth:RateLimitLoginMax"] = "100",
        };

        return new FixedfyApiFactory(settings, enableTestFaultEndpoint: enableTestFaultEndpoint);
    }

    /// <summary>Cuerpo en KEBAB-CASE (convención del servidor: el binder no acepta camelCase
    /// multi-palabra; AGENTS §4).</summary>
    private static HttpContent ProvisionBody(
        string name, string slug, string email, string password) =>
        new StringContent(
            $$"""{"organization-name":{{JsonSerializer.Serialize(name)}},"slug":{{JsonSerializer.Serialize(slug)}},"admin-email":{{JsonSerializer.Serialize(email)}},"admin-password":{{JsonSerializer.Serialize(password)}}}""",
            Encoding.UTF8,
            "application/json");

    private static HttpRequestMessage Authenticated(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    /// <summary>Cuerpo de invitación en KEBAB-CASE (convención del servidor, AGENTS §4).</summary>
    private static HttpContent InviteBody(string email, string role, string password) =>
        new StringContent(
            $$"""{"email":{{JsonSerializer.Serialize(email)}},"role":{{JsonSerializer.Serialize(role)}},"initial-password":{{JsonSerializer.Serialize(password)}}}""",
            Encoding.UTF8,
            "application/json");

    /// <summary>Cuerpo de cambio de contraseña en KEBAB-CASE (convención del servidor, AGENTS §4).</summary>
    private static HttpRequestMessage ChangePasswordRequest(string current, string @new) =>
        new(HttpMethod.Post, ChangePasswordPath)
        {
            Content = new StringContent(
                $$"""{"current-password":{{JsonSerializer.Serialize(current)}},"new-password":{{JsonSerializer.Serialize(@new)}}}""",
                Encoding.UTF8,
                "application/json"),
        };

    /// <summary>Cuerpo de PATCH en KEBAB-CASE: status y/o role (≥1 campo, H11).</summary>
    private static HttpContent PatchBody(string? status = null, string? role = null)
    {
        var parts = new List<string>();
        if (status is not null)
        {
            parts.Add($"\"status\":{JsonSerializer.Serialize(status)}");
        }

        if (role is not null)
        {
            parts.Add($"\"role\":{JsonSerializer.Serialize(role)}");
        }

        return new StringContent($"{{{string.Join(",", parts)}}}", Encoding.UTF8, "application/json");
    }

    /// <summary>Aplica la migración ANTES de tocar los endpoints: los tests anónimos de
    /// provisioning no hacen login, así que nadie crearía el esquema por ellos.</summary>
    private static async Task MigrateAsync(FixedfyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        await db.Database.MigrateAsync();
    }

    private static HttpRequestMessage WithHeader(HttpRequestMessage request, string name, string value)
    {
        request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    /// <summary>Seed del admin del TENANT PRINCIPAL (patrón de AuthEndpointsTests, T4): usuario +
    /// membership TenantAdmin Active en la organización test-tenant (id estable; la garantiza
    /// <see cref="TestTenantSeed.EnsureTestTenantAsync"/> — la migración ya no la siembra, DB-001).</summary>
    private static async Task<Guid> SeedAdminAsync(FixedfyApiFactory factory)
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

        // DB-001: la migración ya no siembra la organización test-tenant — helper compartido.
        await TestTenantSeed.EnsureTestTenantAsync(db, clock);

        var user = User.Create(
            Email.Create(AdminEmail).Value,
            PasswordHash.CreateFromHash(hasher.Hash(AdminPassword)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var organization = await db.Organizations
            .Include(organization => organization.Memberships)
            .SingleAsync(organization => organization.Id == OrganizationId.From(TenantA));

        var addResult = organization.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();

        return user.Id.Value;
    }

    private static async Task<string> LoginAdminAsync(FixedfyApiFactory factory)
    {
        using var factoryClient = factory.CreateClient(CookieLessClient);
        _ = await SeedAdminAsync(factory);
        return await LoginForTokenAsync(factoryClient, AdminEmail, AdminPassword);
    }

    private static async Task<string> LoginAdminTokenAsync(FixedfyApiFactory factory, string email, string password)
    {
        using var client = factory.CreateClient(CookieLessClient);
        return await LoginForTokenAsync(client, email, password);
    }

    private static async Task<string> LoginForTokenAsync(HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, LoginPath)
            {
                Content = JsonContent.Create(new { email, password }),
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    private static async Task<(string AccessToken, string? RefreshCookie, bool PasswordChangeRequired)>
        LoginDetailedAsync(HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, LoginPath)
            {
                Content = JsonContent.Create(new { email, password }),
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var accessToken = document.RootElement.GetProperty("access-token").GetString()!;
        var flag = document.RootElement.GetProperty("password-change-required").GetBoolean();
        return (accessToken, GetRefreshCookie(response), flag);
    }

    /// <summary>Invita a un usuario vía la API real (POST /users) e inicia sesión con la contraseña
    /// temporal: devuelve (email, password, accessToken) del nuevo usuario.</summary>
    private static async Task<(string Email, string Password, string AccessToken)> InviteAndLoginAsync(
        FixedfyApiFactory factory, HttpClient client, string adminToken, string email, string role)
    {
        var password = "Temporal9$";
        using var invite = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody(email, role, password),
            }, adminToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);

        var token = await LoginForTokenAsync(client, email, password);
        return (email, password, token);
    }

    private static async Task<Guid> InviteAndReturnUserIdAsync(
        FixedfyApiFactory factory, HttpClient client, string adminToken, string email)
    {
        using var invite = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody(email, "Agent", "Temporal9$"),
            }, adminToken));

        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        using var document = JsonDocument.Parse(await invite.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Invita a un usuario y lo ACTIVA (PATCH) para tener un target propio gestionable.</summary>
    private static async Task<Guid> SeedTargetUserIdAsync(FixedfyApiFactory factory, HttpClient client, string adminToken)
    {
        var target = await InviteAndReturnUserIdAsync(factory, client, adminToken, "target@fixedfy.test");
        using var activate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{target}")
            {
                Content = JsonContent.Create(new { status = "active" }),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        return target;
    }

    private static async Task<Guid> SeedAdminUserIdAsync(FixedfyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var admin = await db.Users.SingleAsync(user => (string)user.Email == AdminEmail);
        return admin.Id.Value;
    }

    private static Task<HttpResponseMessage> SendWithCookieAsync(
        HttpClient client, string path, string? refreshCookie, string? accessToken = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation("Cookie", $"{AuthEndpoints.RefreshTokenCookieName}={refreshCookie}");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return client.SendAsync(request);
    }

    private static string? GetRefreshCookie(HttpResponseMessage response)
    {
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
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

    /// <summary>Lee el JSON de la respuesta (problem+json o cuerpo normal) como JsonDocument envuelto
    /// en un record con acceso a <c>code</c> y al elemento raíz.</summary>
    private static async Task<TenancyProblem> ReadProblemOrBody(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return new TenancyProblem(document.RootElement.Clone());
    }

    private sealed record TenancyProblem(JsonElement RootElement);
}
