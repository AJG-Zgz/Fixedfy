using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// T6 (spec 003): batería de aislamiento y seguridad NEGATIVA sobre el host REAL (patrón de
/// <see cref="TenancyEndpointsTests"/>, SQLite en archivo temporal) para los casos que T5 no
/// cubría: colisión de email cruzada (F-01 genérico), negativos de rol Reporter/Agent, usuario
/// DESACTIVADO con token vivo (US-4, incluida la revocación efectiva en refresh), gate del primer
/// cambio de contraseña dominando sobre PATCH (C-02), cambio de rol del segundo admin (H11 caso
/// válido, D5), techo y forma del <c>pageSize</c> (F-06), carrera concurrente de slug (F-05) y
/// fail-closed anónimo del testigo C-01. Los usuarios nacen SIEMPRE vía la API real.
/// </summary>
/// <remarks>
/// Cobertura SOLICITADA A T6 que YA existe y NO se duplica aquí (referenciada en el informe):
/// Agent 403 (<see cref="TenancyEndpointsTests.UsersEndpoints_AgentRole_Returns403Forbidden"/>),
/// PATCH cruzado 404 y listado aislado (<see cref="TenancyEndpointsTests.UsersPatch_CrossTenantTarget_Returns404IndistinguishableFromUnknown"/>),
/// autogestión 409 (<see cref="TenancyEndpointsTests.UsersPatch_SelfTarget_Returns409SelfManagement"/>),
/// gate con GET /users + exenciones refresh/logout (TenancyEndpointsTests US-6), rate-limits de
/// provisioning/change-password 429 (TenancyEndpointsTests F-07/US-1), 409 SlugTaken secuencial
/// (TenancyEndpointsTests + dual-BD <c>Provision_DuplicateSlug_Returns201Then409</c>) y el testigo
/// C-01 autenticado (<see cref="TenancyEndpointsTests.FallbackDeny_AuthenticatedUserWithoutExplicitPolicy_Returns403"/>).
/// </remarks>
public sealed class TenancyIsolationNegativeTests
{
    private const string OrganizationsPath = "/api/v1/organizations";
    private const string UsersPath = "/api/v1/users";
    private const string ChangePasswordPath = "/api/v1/me/change-password";
    private const string LoginPath = "/api/v1/auth/login";
    private const string RefreshPath = "/api/v1/auth/refresh";
    private const string FallbackDenyPath = "/__test-only/fallback-deny";

    private const string AdminEmail = "admin@fixedfy.test";
    private const string AdminPassword = "Admin123!";
    private const string TemporalPassword = "Temporal9$";

    private static readonly Guid TenantA = DevSeedData.TenantId;

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    // ---------- F-01: colisión de email cruzada (409 genérico sin filtrar existencias) ----------

    /// <summary>F-01/H9: invitar con el email del admin de OTRA organización ⇒ 409
    /// <c>EmailNotAvailable</c> genérico (mismo código que intra-organización), sin revelar datos
    /// de la otra organización y sin crear ninguna fila en B.</summary>
    [Fact]
    public async Task UsersInvite_EmailMemberOfAnotherOrganization_ReturnsGeneric409WithoutDataLeak()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        // Organización B real (US-1) con su admin y un invitado propio.
        using var orgB = await client.PostAsync(
            OrganizationsPath, ProvisionBody("Otra Organización", "otra-org", "adminB@otra.test", "S3gura!2026"));
        Assert.Equal(HttpStatusCode.Created, orgB.StatusCode);
        var orgBId = (await ReadBodyAsync(orgB)).RootElement.GetProperty("id").GetGuid().ToString();

        var adminBToken = await LoginForTokenAsync(client, "adminB@otra.test", "S3gura!2026");
        using var inviteB = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("userB@otra.test", "Agent", TemporalPassword),
            }, adminBToken));
        Assert.Equal(HttpStatusCode.Created, inviteB.StatusCode);

        // El admin de A intenta invitar con el EMAIL del admin de B.
        using var collision = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("adminB@otra.test", "Agent", TemporalPassword),
            }, adminToken));

        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        var rawBody = await collision.Content.ReadAsStringAsync();
        var problem = await ReadBodyAsync(collision);
        Assert.Equal("EmailNotAvailable", problem.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("Otra Organización", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("otra-org", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(orgBId, rawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("userB@otra.test", rawBody, StringComparison.OrdinalIgnoreCase);

        // Nada se creó en B (su directorio sigue con admin + invitado) ni en A.
        using var listB = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), adminBToken));
        Assert.Equal("2", listB.SingleHeaderValue("X-Total-Count"));

        using var listA = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), adminToken));
        Assert.Equal("1", listA.SingleHeaderValue("X-Total-Count"));
    }

    // ---------- US-4: negativos de rol con membership ACTIVA (autorización por BD, D5) ----------

    /// <summary>US-4/§2: Agent y Reporter ACTIVOS (gate ya levantado) no gestionan usuarios —
    /// 403 Forbidden en GET/POST/PATCH /users. El caso Agent de T5 se repite aquí para que la
    /// batería de T6 sea autosuficiente; Reporter es el caso nuevo.</summary>
    [Theory]
    [InlineData("Agent")]
    [InlineData("Reporter")]
    public async Task UsersEndpoints_ActiveNonAdminRole_Returns403ForbiddenOnAllUserEndpoints(string role)
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var email = $"{role.ToLowerInvariant()}@fixedfy.test";
        var memberId = await InviteAndReturnUserIdAsync(factory, client, adminToken, email, role);

        // Activar y completar el primer cambio de contraseña: solo entonces el gate deja de
        // dominar y el 403 es el de la POLÍTICA de permiso (no el del gate).
        using var activate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{memberId}")
            {
                Content = PatchBody(status: "active"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var (firstToken, _, _) = await LoginDetailedAsync(client, email, TemporalPassword);
        using var complete = await client.SendAsync(
            Authenticated(ChangePasswordRequest(TemporalPassword, "ClaveMiembro9$"), firstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);

        var (memberToken, _, gateFlag) = await LoginDetailedAsync(client, email, "ClaveMiembro9$");
        Assert.False(gateFlag);

        var requests = new[]
        {
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), memberToken),
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody("nuevo@fixedfy.test", "Agent", TemporalPassword),
            }, memberToken),
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{memberId}")
            {
                Content = PatchBody(role: "TenantAdmin"),
            }, memberToken),
        };

        foreach (var request in requests)
        {
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var problem = await ReadBodyAsync(response);
            Assert.Equal("Forbidden", problem.RootElement.GetProperty("code").GetString());
        }
    }

    /// <summary>US-4/D5: usuario DESACTIVADO con access token aún vivo (15m) — el snapshot por BD
    /// corta el acceso de inmediato: 403 <c>NoActiveMembership</c> (no Forbidden de permiso, la
    /// membership ya no es usable), el REFRESH con su cookie también se deniega (revalidación de
    /// membership en cada uso, design §3.4) y un nuevo login resulta 403 NoActiveMembership.</summary>
    [Fact]
    public async Task DeactivatedUser_WithLiveAccessToken_EndpointRefreshAndLogin_Return403NoActiveMembership()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var workerId = await InviteAndReturnUserIdAsync(factory, client, adminToken, "worker@fixedfy.test", "Agent");
        using var activate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{workerId}")
            {
                Content = PatchBody(status: "active"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        // El trabajador completa su primer cambio de contraseña (gate levantado) y re-inicia sesión.
        var (firstToken, _, _) = await LoginDetailedAsync(client, "worker@fixedfy.test", TemporalPassword);
        using var complete = await client.SendAsync(
            Authenticated(ChangePasswordRequest(TemporalPassword, "ClaveWorker9$"), firstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        var (liveToken, liveCookie, _) = await LoginDetailedAsync(client, "worker@fixedfy.test", "ClaveWorker9$");

        // Desactivación por el admin: el token EN VIVO deja de valer al instante (US-4).
        using var deactivate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{workerId}")
            {
                Content = PatchBody(status: "deactivated"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        using var blockedEndpoint = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), liveToken));
        Assert.Equal(HttpStatusCode.Forbidden, blockedEndpoint.StatusCode);
        var endpointProblem = await ReadBodyAsync(blockedEndpoint);
        Assert.Equal("NoActiveMembership", endpointProblem.RootElement.GetProperty("code").GetString());

        // Refresh con el cookie vivo: la desactivación REVOCÓ los refresh tokens del usuario
        // (BK-03, AUD-01) — el refresh queda denegado por TokenReused (401). La revalidación de
        // membership en cada uso (design §3.4) sigue siendo la segunda capa para tokens no
        // revocados; la revocación previa domina (endurecimiento, más estricto que el 403).
        using var blockedRefresh = await SendWithCookieAsync(client, RefreshPath, liveCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, blockedRefresh.StatusCode);
        var refreshProblem = await ReadBodyAsync(blockedRefresh);
        Assert.Equal("TokenReused", refreshProblem.RootElement.GetProperty("code").GetString());

        // Nuevo login: la membership Deactivated no es resoluble ⇒ 403 NoActiveMembership.
        using var blockedLogin = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, LoginPath)
            {
                Content = JsonContent.Create(new { email = "worker@fixedfy.test", password = "ClaveWorker9$" }),
            });
        Assert.Equal(HttpStatusCode.Forbidden, blockedLogin.StatusCode);
        var loginProblem = await ReadBodyAsync(blockedLogin);
        Assert.Equal("NoActiveMembership", loginProblem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>
    /// BK-03 (AUD-01): la desactivación REVOCa los refresh tokens del miembro en el mismo commit.
    /// Desactivar ⇒ el refresh con el cookie PREVIO queda denegado (TokenReused, 401); y
    /// REACTIVAR no renace la sesión: el MISMO cookie sigue denegado (sin el fix, la sesión
    /// renacía con 200 sin re-autenticación). El miembro reactivado vuelve a entrar SOLO con un
    /// login nuevo. Caso de control: un miembro nunca desactivado sigue rotando su refresh (200).
    /// </summary>
    [Fact]
    public async Task DeactivateMemberThenReactivate_PreDeactivationRefreshCookieStaysDeniedWhileControlMemberRefreshes()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        // Miembro objetivo (se desactivará) y miembro de control (nunca se toca). El target se
        // ACTIVA antes de iniciar sesión: el dominio solo permite desactivar un miembro Active
        // (transiciones §6; un Invited ni siquiera puede desactivarse). Un Invited sí puede
        // iniciar sesión (el refresh está exento del gate), pero el escenario BK-03 es el
        // miembro activo con sesión viva.
        var targetUserId = await InviteAndReturnUserIdAsync(factory, client, adminToken, "target@fixedfy.test", "Agent");
        using var activateTarget = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{targetUserId}")
            {
                Content = PatchBody(status: "active"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activateTarget.StatusCode);
        var (_, targetCookie, _) = await LoginDetailedAsync(client, "target@fixedfy.test", TemporalPassword);

        await InviteAndReturnUserIdAsync(factory, client, adminToken, "control@fixedfy.test", "Agent");
        var (_, controlCookie, _) = await LoginDetailedAsync(client, "control@fixedfy.test", TemporalPassword);

        // Desactivación por el admin: la revocación de los refresh tokens viaja en el commit.
        using var deactivate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{targetUserId}")
            {
                Content = PatchBody(status: "deactivated"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        // Refresh con el cookie previo a la desactivación: DENEGADO (token revocado ⇒ TokenReused).
        using var blockedWhileDeactivated = await SendWithCookieAsync(client, RefreshPath, targetCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, blockedWhileDeactivated.StatusCode);
        var deactivatedProblem = await ReadBodyAsync(blockedWhileDeactivated);
        Assert.Equal("TokenReused", deactivatedProblem.RootElement.GetProperty("code").GetString());

        // Reactivación: el invariante lo permite (el actor es otro admin activo).
        using var reactivate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{targetUserId}")
            {
                Content = PatchBody(status: "active"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);

        // El MISMO cookie previo SIGUE denegado: la sesión no renace sin re-autenticación.
        using var blockedAfterReactivation = await SendWithCookieAsync(client, RefreshPath, targetCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, blockedAfterReactivation.StatusCode);
        var reactivatedProblem = await ReadBodyAsync(blockedAfterReactivation);
        Assert.Equal("TokenReused", reactivatedProblem.RootElement.GetProperty("code").GetString());

        // El reingreso del miembro reactivado es con LOGIN nuevo (no con la cadena vieja).
        using var reLogin = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, LoginPath)
            {
                Content = JsonContent.Create(new { email = "target@fixedfy.test", password = TemporalPassword }),
            });
        Assert.Equal(HttpStatusCode.OK, reLogin.StatusCode);

        // Control: el miembro nunca desactivado rota su refresh con normalidad (200 + access token).
        using var controlRefresh = await SendWithCookieAsync(client, RefreshPath, controlCookie);
        Assert.Equal(HttpStatusCode.OK, controlRefresh.StatusCode);
        using var controlDocument = JsonDocument.Parse(await controlRefresh.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(controlDocument.RootElement.GetProperty("access-token").GetString()));
    }

    // ---------- H11: último admin sobre la combinación resultante ----------

    /// <summary>H11 (caso VÁLIDO): con OTRO admin activo presente (el propio actor), degradar al
    /// segundo admin es 200; y por D5 el access token EN VIVO del degradado pierde el permiso en
    /// la siguiente petición (permisos por BD, no por claims).</summary>
    [Fact]
    public async Task UsersPatch_DemoteSecondAdminWithActorActiveAdminPresent_Returns200AndRevokesAccessImmediately()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var secondAdminId = await InviteAndReturnUserIdAsync(factory, client, adminToken, "admin2@fixedfy.test", "TenantAdmin");
        using var activate = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{secondAdminId}")
            {
                Content = PatchBody(status: "active"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        // El segundo admin completa su primer cambio de contraseña y verifica su acceso.
        var (firstToken, _, _) = await LoginDetailedAsync(client, "admin2@fixedfy.test", TemporalPassword);
        using var complete = await client.SendAsync(
            Authenticated(ChangePasswordRequest(TemporalPassword, "ClaveAdmin29$"), firstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        var (secondAdminToken, _, _) = await LoginDetailedAsync(client, "admin2@fixedfy.test", "ClaveAdmin29$");

        using var before = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), secondAdminToken));
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        // El actor (único otro admin activo) degrada al segundo admin: combinación resultante
        // deja un TenantAdmin activo (el actor) ⇒ 200.
        using var demote = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{secondAdminId}")
            {
                Content = PatchBody(role: "Agent"),
            }, adminToken));

        Assert.Equal(HttpStatusCode.OK, demote.StatusCode);
        var body = (await ReadBodyAsync(demote)).RootElement;
        Assert.Equal("Agent", body.GetProperty("role").GetString());
        Assert.Equal("active", body.GetProperty("status").GetString());

        // D5: el token en vivo del degradado ya NO lista usuarios (permisos por BD por petición).
        using var after = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, UsersPath), secondAdminToken));
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        var afterProblem = await ReadBodyAsync(after);
        Assert.Equal("Forbidden", afterProblem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>H11 (nota de alcance): el 422 <c>LastActiveAdmin</c> no es alcanzable por HTTP con
    /// un actor legítimo — el actor de <c>User:Manage</c> es SIEMPRE un TenantAdmin activo de la
    /// organización (D5), así que la combinación resultante nunca se queda sin admin (el propio
    /// intento de autodesactivación queda cortado por 409 SelfManagement, cubierto en T5). El
    /// invariante sigue probado como defensa en profundidad en Domain
    /// (<c>OrganizationTests</c>) y Application (<c>ManageUserCommandTests</c>); aquí se fijan los
    /// dos comportamientos HTTP observables: el caso válido 200 (test anterior) y la vía de
    /// autogestión 409. Este test documenta el guardia: desactivar al ÚNICO otro admin es válido,
    /// pero el admin restante ya no puede desactivarse a sí mismo (409, nunca 422 vía API).</summary>
    [Fact]
    public async Task UsersPatch_LastActiveAdminGuard_ViaSelfManagement409_NeverLeavesOrgWithoutAdmin()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        var adminUserId = await SeedAdminUserIdAsync(factory);

        // Único admin activo (el actor): su única "ruta" hacia un org sin admin sería autogestión,
        // y está bloqueada por contrato (409 SelfManagement, no 422 — el gate del pipeline
        // precede al handler).
        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{adminUserId}")
            {
                Content = PatchBody(status: "deactivated"),
            }, adminToken));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadBodyAsync(response);
        Assert.Equal("SelfManagement", problem.RootElement.GetProperty("code").GetString());
    }

    // ---------- C-02/H6: el gate del primer cambio de contraseña domina sobre PATCH ----------

    /// <summary>US-6/C-02: un Invited con token válido que llama PATCH /users/{id} recibe 403
    /// <c>PasswordChangeRequired</c> — el gate del pipeline precede al handler: el código NUNCA es
    /// el del handler (ni SelfManagement 409 ni Forbidden de permiso).</summary>
    [Fact]
    public async Task UsersPatch_ByInvitedUserWithGatePending_Returns403PasswordChangeRequired()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);
        await InviteAndReturnUserIdAsync(factory, client, adminToken, "leo@fixedfy.test", "Agent");
        var adminUserId = await SeedAdminUserIdAsync(factory);

        var (invitedToken, _, gateFlag) = await LoginDetailedAsync(client, "leo@fixedfy.test", TemporalPassword);
        Assert.True(gateFlag);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"{UsersPath}/{adminUserId}")
            {
                Content = PatchBody(status: "active"),
            }, invitedToken));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await ReadBodyAsync(response);
        Assert.Equal("PasswordChangeRequired", problem.RootElement.GetProperty("code").GetString());
    }

    // ---------- F-06: forma del pageSize ----------

    /// <summary>F-06: pageSize &lt; 1 (0 o negativo) ⇒ 400 ValidationFailed (solo el EXCESO se
    /// clampea; la forma inválida se rechaza).</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task UsersList_PageSizeBelowMinimum_Returns400ValidationFailed(string rawPageSize)
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, $"{UsersPath}?page=1&pageSize={rawPageSize}"), adminToken));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadBodyAsync(response);
        Assert.Equal("ValidationFailed", problem.RootElement.GetProperty("code").GetString());
    }

    /// <summary>F-06 (techo observable): con 102 usuarios del tenant (seed + 101 invitados),
    /// <c>pageSize=1000</c> se CLAMPEA a 100 — el ítem 100 completa la página, el total (cabecera
    /// X-Total-Count) sigue siendo 102 y la página 2 entrega los 2 restantes.</summary>
    [Fact]
    public async Task UsersList_PageSize1000_IsClampedTo100WithRealTotalCount()
    {
        using var factory = CreateFactory();
        var adminToken = await LoginAdminAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        for (var index = 0; index < 101; index++)
        {
            using var invite = await client.SendAsync(
                Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
                {
                    Content = InviteBody($"bulk-{index:D3}@fixedfy.test", "Agent", TemporalPassword),
                }, adminToken));
            Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        }

        using var firstPage = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, $"{UsersPath}?page=1&pageSize=1000"), adminToken));

        Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
        Assert.Equal("102", firstPage.SingleHeaderValue("X-Total-Count"));
        using var firstDocument = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync());
        Assert.Equal(100, firstDocument.RootElement.GetArrayLength());

        // La página siguiente entrega el resto: el clamp no descarta filas.
        using var secondPage = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, $"{UsersPath}?page=2&pageSize=1000"), adminToken));
        Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
        using var secondDocument = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
        Assert.Equal(2, secondDocument.RootElement.GetArrayLength());
    }

    // ---------- F-05: carrera concurrente de slug (constraint único como árbitro) ----------

    /// <summary>US-1/F-05: dos POST concurrentes con el MISMO slug ⇒ exactamente UN 201 y el otro
    /// 409 <c>SlugTaken</c>; jamás un 5xx (el índice único es el árbitro final).</summary>
    [Fact]
    public async Task Provision_TwoConcurrentPostsWithSameSlug_ExactlyOneCreatedOtherConflict()
    {
        using var factory = CreateFactory();
        await MigrateAsync(factory);
        var client = factory.CreateClient(CookieLessClient);

        var first = client.PostAsync(
            OrganizationsPath,
            ProvisionBody("Carrera Uno", "carrera-slug", "uno@carrera.test", "S3gura!2026"));
        var second = client.PostAsync(
            OrganizationsPath,
            ProvisionBody("Carrera Dos", "carrera-slug", "dos@carrera.test", "S3gura!2026"));
        await Task.WhenAll(first, second);

        using var firstResponse = first.Result;
        using var secondResponse = second.Result;
        var statuses = new[] { firstResponse.StatusCode, secondResponse.StatusCode };

        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Created));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Conflict));
        Assert.All(statuses, status => Assert.True((int)status < 500, $"5xx en la carrera: {(int)status}"));

        var conflictResponse = firstResponse.StatusCode == HttpStatusCode.Conflict ? firstResponse : secondResponse;
        var conflictBody = await conflictResponse.Content.ReadAsStringAsync();
        Assert.Contains("SlugTaken", conflictBody, StringComparison.Ordinal);
    }

    // ---------- C-01: fail-closed también para anónimos ----------

    /// <summary>C-01: el testigo sin política explícita es INACCESIBLE también para anónimos
    /// (complemento del caso autenticado de T5). Comportamiento real del middleware de
    /// autorización: al anónimo le corresponde el CHALLENGE (401 ProblemDetails de StatusCodePages),
    /// no el 403 del Forbid — lo importante es la denegación fail-closed: el cuerpo del endpoint
    /// jamás se ejecuta. NOTA para el orquestador: el comentario de Program.cs (seam
    /// /__test-only/fallback-deny) dice "anónimo ⇒ 403"; el contrato observable es 401 — se
    /// reporta como hallazgo documental, sin cambio de producto.</summary>
    [Fact]
    public async Task FallbackDeny_AnonymousRequest_IsDeniedWithChallenge401WithoutExecutingEndpoint()
    {
        using var factory = CreateFactory(enableTestFaultEndpoint: true);
        var client = factory.CreateClient(CookieLessClient);

        using var response = await client.GetAsync(FallbackDenyPath);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var rawBody = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Reached", rawBody, StringComparison.Ordinal); // el cuerpo OK jamás se ejecuta
    }

    // ---------- helpers (patrón de TenancyEndpointsTests) ----------

    private static FixedfyApiFactory CreateFactory(bool enableTestFaultEndpoint = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-tenancy-negative-tests");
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

    private static async Task MigrateAsync(FixedfyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        await db.Database.MigrateAsync();
    }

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

    private static async Task<Guid> InviteAndReturnUserIdAsync(
        FixedfyApiFactory factory, HttpClient client, string adminToken, string email, string role)
    {
        using var invite = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = InviteBody(email, role, TemporalPassword),
            }, adminToken));

        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        using var document = JsonDocument.Parse(await invite.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SeedAdminUserIdAsync(FixedfyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var admin = await db.Users.SingleAsync(user => (string)user.Email == AdminEmail);
        return admin.Id.Value;
    }

    private static HttpRequestMessage Authenticated(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static HttpContent ProvisionBody(
        string name, string slug, string email, string password) =>
        new StringContent(
            $$"""{"organization-name":{{JsonSerializer.Serialize(name)}},"slug":{{JsonSerializer.Serialize(slug)}},"admin-email":{{JsonSerializer.Serialize(email)}},"admin-password":{{JsonSerializer.Serialize(password)}}}""",
            Encoding.UTF8,
            "application/json");

    private static HttpContent InviteBody(string email, string role, string password) =>
        new StringContent(
            $$"""{"email":{{JsonSerializer.Serialize(email)}},"role":{{JsonSerializer.Serialize(role)}},"initial-password":{{JsonSerializer.Serialize(password)}}}""",
            Encoding.UTF8,
            "application/json");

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

    private static HttpRequestMessage ChangePasswordRequest(string current, string @new) =>
        new(HttpMethod.Post, ChangePasswordPath)
        {
            Content = new StringContent(
                $$"""{"current-password":{{JsonSerializer.Serialize(current)}},"new-password":{{JsonSerializer.Serialize(@new)}}}""",
                Encoding.UTF8,
                "application/json"),
        };

    private static Task<HttpResponseMessage> SendWithCookieAsync(
        HttpClient client, string path, string? refreshCookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation("Cookie", $"{AuthEndpoints.RefreshTokenCookieName}={refreshCookie}");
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

    private static async Task<ProblemDocument> ReadBodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return new ProblemDocument(document.RootElement.Clone());
    }

    private sealed record ProblemDocument(JsonElement RootElement);
}
