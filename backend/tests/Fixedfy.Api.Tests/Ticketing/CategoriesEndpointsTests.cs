using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// Integración de CATEGORÍAS de taxonomía sobre el host REAL (spec 005, US-1…US-4, T4): semilla
/// perezosa D3 al primer GET de un tenant vacío (y auditoría <c>TaxonomySeeded</c>), listado
/// completo con inactivas, 201+Location, PATCH parcial, 409 duplicado (exacto e insensible a
/// mayúsculas), 422 de límite, 404 UNIFORME (id inexistente ≡ cross-tenant, sin oráculo),
/// aislamiento A-no-ve-B, 403 sin <c>Tenant:Configure</c> (Agent/Reporter LEEN, no mutan —
/// condición ratificada de T2), 401 sin sesión y gates heredados de 003/004.
/// </summary>
public sealed class CategoriesEndpointsTests
{
    private const string CategoriesPath = "/api/v1/categories";

    [Fact]
    public async Task List_EmptyTenant_SeedsFiveDefaultsAndReturnsThemWithSeedAudited()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(5, body.GetArrayLength());

        // D5: los defaults semilla del tenant, con su descripción y estado activo.
        var names = body.EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToList();
        Assert.Equal(
            new[] { "Cuentas y accesos", "Hardware", "Otro", "Redes y conectividad", "Software" },
            names); // US-2: orden por NameKey (ordinal, uppercase invariant)

        var hardware = body.EnumerateArray().First(item => item.GetProperty("name").GetString() == "Hardware");
        Assert.Null(hardware.GetProperty("description").GetString()); // D5: semilla sin descripción
        Assert.True(hardware.GetProperty("is-active").GetBoolean());
        Assert.False(hardware.GetProperty("created-at").GetString() is null);

        // Formato kebab-case del contrato (§5): sin claves Pascal/camel ajenas.
        Assert.Equal(
            new[] { "id", "name", "description", "is-active", "created-at" }
                .OrderBy(name => name, StringComparer.Ordinal),
            hardware.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        // US-1 (§9): la semilla es una mutación auditada con la acción agregada.
        Assert.Equal(1, await CountAuditAsync(factory, action: "TaxonomySeeded"));
    }

    [Fact]
    public async Task List_SecondGetAfterSeed_DoesNotSeedAgain()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using (var first = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var second = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken)))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            var body = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(5, body.GetArrayLength()); // idempotente: un solo juego de defaults
        }

        Assert.Equal(1, await CountAuditAsync(factory, action: "TaxonomySeeded"));
    }

    [Fact]
    public async Task List_TenantWithExistingEntries_DoesNotSeed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        // El Admin ya creó UNA categoría: la semilla es todo-o-nada y NO rellena faltantes (US-1).
        using var create = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(Post(CategoriesPath, """{"name":"Impresoras"}"""), adminToken));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var list = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, body.GetArrayLength());

        // Lecturas sin semilla: sin auditoría (§9); la única entrada es CategoryCreated.
        Assert.Equal(0, await CountAuditAsync(factory, action: "TaxonomySeeded"));
        Assert.Equal(1, await CountAuditAsync(factory, action: "CategoryCreated"));
    }

    [Fact]
    public async Task Create_ValidBody_Returns201WithLocationAndAudited()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminUserId = await TaxonomyTestSupport.SeedAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var adminToken = await TaxonomyTestSupport.LoginForTokenAsync(
            client, TaxonomyTestSupport.AdminEmail, TaxonomyTestSupport.Password);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"Redes","description":"Averías de red"}"""), adminToken));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Redes", body.GetProperty("name").GetString());
        Assert.Equal("Averías de red", body.GetProperty("description").GetString());
        Assert.True(body.GetProperty("is-active").GetBoolean());

        // 201 + Location /api/v1/categories/{id} (contrato §5; URI relativa en el host de pruebas).
        Assert.NotNull(response.Headers.Location);
        Assert.EndsWith($"/api/v1/categories/{id}", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        // Auditoría §9: acción, entidad, id y actor (el actor sale SOLO del token).
        var audit = Assert.Single(await ReadAuditAsync(factory, action: "CategoryCreated"));
        Assert.Equal(TaxonomyTestSupport.TenantA, audit.TenantId);
        Assert.Equal(adminUserId, audit.ActorId);
        Assert.Equal(id.ToString(), audit.EntityId);
        // BE-AUD-01 (017): el nombre es TEXTO LIBRE del usuario — el diff lleva su LONGITUD
        // (patrón bodyLength) y JAMÁS el contenido.
        Assert.Contains("\"nameLength\":5", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("Redes", audit.Diff, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Impresoras", "Impresoras")] // exacto
    [InlineData("Impresoras", "impresoras")] // US-3: mismo NameKey, sin distinguir mayúsculas
    [InlineData("Impresoras", "  IMPRESORAS  ")] // y sin distinguir espacios (trim)
    public async Task Create_DuplicateNameAcrossCase_Returns409CategoryDuplicateNameWithoutCreating(
        string existingName,
        string attemptedName)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var first = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, $$"""{"name":{{TaxonomyTestSupport.Json(existingName)}}}"""), adminToken));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var second = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, $$"""{"name":{{TaxonomyTestSupport.Json(attemptedName)}}}"""), adminToken));

        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(second);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("CategoryDuplicateName", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString())); // ProblemDetails ES/EN

        // Nada se creó: sigue habiendo UNA sola categoría.
        using var list = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken));
        var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, body.GetArrayLength());
    }

    /// <summary>US-3 (regla de dominio 3): la entrada nº 201 falla con 422. El conteo se siembra
    /// DIRECTAMENTE en la BD de pruebas (vía las raíces del Domain sobre el DbContext del host):
    /// es la única forma viable de llegar al límite sin 201 peticiones.</summary>
    [Fact]
    public async Task Create_ExceedingTwoHundredEntries_Returns422TaxonomyLimitExceeded()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        await SeedCategoriesAsync(factory, 200);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"Una más"}"""), adminToken));

        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("TaxonomyLimitExceeded", code);
    }

    [Fact]
    public async Task Create_InvalidShape_Returns400ValidationFailed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var emptyName = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":""}"""), adminToken));
        var (emptyStatus, emptyCode, _) = await TaxonomyTestSupport.ReadProblemAsync(emptyName);
        Assert.Equal(HttpStatusCode.BadRequest, emptyStatus);
        Assert.Equal("ValidationFailed", emptyCode);

        using var absentBody = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"description":"sin nombre"}"""), adminToken));
        var (absentStatus, absentCode, _) = await TaxonomyTestSupport.ReadProblemAsync(absentBody);
        Assert.Equal(HttpStatusCode.BadRequest, absentStatus);
        Assert.Equal("ValidationFailed", absentCode);
    }

    [Fact]
    public async Task Patch_PartialBody_UpdatesFieldsAndAudits()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var categoryId = await CreateCategoryAsync(client, adminToken, "Equipos", "Descripción inicial");

        // PATCH parcial SOLO con is-active y description (D2: desactivar no borra).
        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{categoryId}", """{"description":"Descripción nueva","is-active":false}"""), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Equipos", body.GetProperty("name").GetString()); // campo ausente: sin cambio
        Assert.Equal("Descripción nueva", body.GetProperty("description").GetString());
        Assert.False(body.GetProperty("is-active").GetBoolean());

        // La lista del Admin SIGUE mostrando las inactivas (US-2).
        using var list = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken));
        var listed = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, listed.GetArrayLength());
        Assert.False(listed[0].GetProperty("is-active").GetBoolean());

        // Reactivación por PATCH (US-4).
        using var reactivate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{categoryId}", """{"is-active":true}"""), adminToken));
        Assert.True(
            JsonDocument.Parse(await reactivate.Content.ReadAsStringAsync())
                .RootElement.GetProperty("is-active").GetBoolean());

        // Auditoría con diff old→new de los campos presentes (patrón ManagedUser). El diff es
        // JSON interno: se PARSEA (el serializador de Application escapa el no-ASCII como
        // \uXXXX; el documento decodifica igual).
        var updates = await ReadAuditAsync(factory, action: "CategoryUpdated");
        Assert.Equal(2, updates.Count); // desactivar + reactivar (ambas con cambio de estado)
        var editEntry = Assert.Single(
            updates, entry => entry.Diff!.Contains("\"description\":{\"previous\":", StringComparison.Ordinal));
        using var diff = JsonDocument.Parse(editEntry.Diff!);
        Assert.Null(diff.RootElement.GetProperty("name").GetString()); // campo ausente en el PATCH
        Assert.Equal(
            "Descripción inicial",
            diff.RootElement.GetProperty("description").GetProperty("previous").GetString());
        Assert.Equal(
            "Descripción nueva",
            diff.RootElement.GetProperty("description").GetProperty("current").GetString());
        Assert.True(diff.RootElement.GetProperty("isActive").GetProperty("previous").GetBoolean());
        Assert.False(diff.RootElement.GetProperty("isActive").GetProperty("current").GetBoolean());
    }

    [Fact]
    public async Task Patch_EmptyBody_Returns400ValidationFailed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var categoryId = await CreateCategoryAsync(client, adminToken, "Equipos", null);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{categoryId}", "{}"), adminToken));

        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
    }

    [Fact]
    public async Task Patch_UnknownId_Returns404CategoryNotFound()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{Guid.NewGuid()}", """{"name":"Nada"}"""), adminToken));

        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("CategoryNotFound", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
    }

    /// <summary>US-4: id de OTRO tenant es el MISMO 404 que un id inexistente (sin oráculo de
    /// existencia cross-tenant) — mismo estado, mismo código y mismo cuerpo.</summary>
    [Fact]
    public async Task Patch_CrossTenantId_ReturnsIdentical404AsUnknownId()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        // Tenant B real (US-1 de 003) con una categoría propia.
        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-taxonomia");
        using var createdB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"Categoría de B"}"""), adminBToken));
        Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);
        var foreignId = JsonDocument.Parse(await createdB.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var crossTenant = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{foreignId}", """{"name":"Pirateada"}"""), adminToken));
        using var unknown = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{Guid.NewGuid()}", """{"name":"Pirateada"}"""), adminToken));

        var crossStatus = crossTenant.StatusCode;
        var unknownStatus = unknown.StatusCode;
        Assert.Equal(HttpStatusCode.NotFound, crossStatus);
        Assert.Equal(HttpStatusCode.NotFound, unknownStatus);

        var crossBody = await crossTenant.Content.ReadAsStringAsync();
        var unknownBody = await unknown.Content.ReadAsStringAsync();
        Assert.Contains("CategoryNotFound", crossBody, StringComparison.Ordinal);
        // Idénticos salvo trace-id/instance: el código y el detalle (texto) coinciden sin filtrar
        // el id ajeno.
        Assert.DoesNotContain(foreignId.ToString(), crossBody, StringComparison.Ordinal);
        var crossCode = JsonDocument.Parse(crossBody).RootElement.GetProperty("code").GetString();
        var unknownCode = JsonDocument.Parse(unknownBody).RootElement.GetProperty("code").GetString();
        Assert.Equal(unknownCode, crossCode);

        // B conserva su categoría intacta.
        using var listB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminBToken));
        var listBBody = JsonDocument.Parse(await listB.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, listBBody.GetArrayLength());
        Assert.Equal("Categoría de B", listBBody[0].GetProperty("name").GetString());
    }

    /// <summary>US-2 (aislamiento obligatorio): el tenant A jamás ve entradas del tenant B, y el
    /// filtro de lista sigue teniendo la sección de semilla propia.</summary>
    [Fact]
    public async Task List_TenantADoesNotSeeTenantBEntries()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-listas");
        using var createdB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"Solo de B"}"""), adminBToken));
        Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);

        using var listA = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken));
        var listABody = await listA.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        Assert.DoesNotContain("Solo de B", listABody, StringComparison.Ordinal);
        Assert.Equal(5, JsonDocument.Parse(listABody).RootElement.GetArrayLength()); // semilla de A

        using var listB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminBToken));
        var listBBody = JsonDocument.Parse(await listB.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, listBBody.GetArrayLength()); // B NO recibe la semilla de A (por tenant)
        Assert.Equal("Solo de B", listBBody[0].GetProperty("name").GetString());
    }

    /// <summary>US-3 (condición ratificada de T2): Agent/Reporter con sesión plena LEEN la
    /// taxonomía (200) pero NUNCA mutan (403 Forbidden de la política, AGENTS §3).</summary>
    [Theory]
    [InlineData("Agent")]
    [InlineData("Reporter")]
    public async Task Mutations_NonAdminActiveRole_Returns403WhileReadStaysAllowed(string role)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        var memberToken = await TaxonomyTestSupport.InviteActivateAndLoginAsync(
            factory, client, adminToken, $"{role.ToLowerInvariant()}-tax@fixedfy.test", role);

        using var read = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, CategoriesPath), memberToken));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        using var create = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"No permitido"}"""), memberToken));
        var (createStatus, createCode, _) = await TaxonomyTestSupport.ReadProblemAsync(create);
        Assert.Equal(HttpStatusCode.Forbidden, createStatus);
        Assert.Equal("Forbidden", createCode);

        using var patch = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{CategoriesPath}/{Guid.NewGuid()}", """{"is-active":false}"""), memberToken));
        var (patchStatus, patchCode, _) = await TaxonomyTestSupport.ReadProblemAsync(patch);
        Assert.Equal(HttpStatusCode.Forbidden, patchStatus);
        Assert.Equal("Forbidden", patchCode);
    }

    [Fact]
    public async Task Mutations_WithoutSession_Return401()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var list = await client.GetAsync(CategoriesPath);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);

        using var create = await client.SendAsync(Post(CategoriesPath, """{"name":"Anónimo"}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);

        using var patch = await client.SendAsync(Patch($"{CategoriesPath}/{Guid.NewGuid()}", """{"name":"Anónimo"}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, patch.StatusCode);
    }

    /// <summary>Gates heredados (003/H6): un admin con el PRIMER cambio de contraseña pendiente
    /// queda bloqueado ANTES del permiso (el código del gate domina, D7).</summary>
    [Fact]
    public async Task Create_AdminWithPasswordChangeRequired_Returns403PasswordChangeRequired()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        await TaxonomyTestSupport.SeedAdminAsync(factory, passwordChangeRequired: true);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (adminToken, gateFlag) = (await TaxonomyTestSupport.LoginDetailedAsync(
            client, TaxonomyTestSupport.AdminEmail, TaxonomyTestSupport.Password));
        Assert.True(gateFlag);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"Bloqueada"}"""), adminToken));

        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("PasswordChangeRequired", code);
    }

    /// <summary>Gates heredados (004/D8): un TenantAdmin sin 2FA con el flag de obligatoriedad
    /// activo queda bloqueado en mutaciones y lecturas de la taxonomía.</summary>
    [Fact]
    public async Task Mutations_AdminWithoutTwoFactorWhenEnforced_Returns403TwoFactorRequired()
    {
        var enforceGate = new Dictionary<string, string?>
        {
            ["Identity:TwoFactor:EnforceForTenantAdmin"] = "true",
        };

        using var factory = TaxonomyTestSupport.CreateFactory(enforceGate);
        await TaxonomyTestSupport.SeedAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var adminToken = await TaxonomyTestSupport.LoginForTokenAsync(
            client, TaxonomyTestSupport.AdminEmail, TaxonomyTestSupport.Password);

        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, CategoriesPath), adminToken));
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        var listCode = JsonDocument.Parse(await list.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal("TwoFactorRequired", listCode);

        using var create = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, """{"name":"Bloqueada 2FA"}"""), adminToken));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        var createCode = JsonDocument.Parse(await create.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal("TwoFactorRequired", createCode);
    }

    // ---------- helpers ----------

    private static HttpRequestMessage Post(string path, string kebabJson) =>
        new(HttpMethod.Post, path)
        {
            Content = new StringContent(kebabJson, Encoding.UTF8, "application/json"),
        };

    private static HttpRequestMessage Patch(string path, string kebabJson) =>
        new(HttpMethod.Patch, path)
        {
            Content = new StringContent(kebabJson, Encoding.UTF8, "application/json"),
        };

    private static async Task<Guid> CreateCategoryAsync(
        HttpClient client, string adminToken, string name, string? description)
    {
        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(CategoriesPath, $$"""{"name":{{TaxonomyTestSupport.Json(name)}},"description":{{TaxonomyTestSupport.Json(description)}}}"""), adminToken));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Siembra N categorías DIRECTAMENTE en la BD de pruebas (raíces del Domain sobre
    /// el DbContext del host): solo para alcanzar el límite de 200 de la regla 3. D4 (spec 016,
    /// DB-002): el seed corre fuera de request, así que usa su PROPIO contexto de semilla con el
    /// tenant que siembra (patrón del DevSeedRunner; ver
    /// <see cref="TestTenantSeed.CreateSeedContext"/>) — el contexto DI sin tenant rechazaría la
    /// escritura por diseño.</summary>
    private static async Task SeedCategoriesAsync(FixedfyApiFactory factory, int count)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        await using var db = TestTenantSeed.CreateSeedContext(services, TaxonomyTestSupport.TenantA);
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var organizationId = OrganizationId.From(TaxonomyTestSupport.TenantA);
        for (var index = 0; index < count; index++)
        {
            var created = Category.Create(
                organizationId, $"Categoría {index:D4}", description: null, clock);
            Assert.True(created.IsSuccess, created.Error.Description);
            db.Set<Category>().Add(created.Value);
        }

        await db.SaveChangesAsync();
    }

    private static async Task<int> CountAuditAsync(FixedfyApiFactory factory, string action)
        => (await ReadAuditAsync(factory, action)).Count;

    /// <summary>Lectura de la tabla AuditLogs para verificación. El filtro global de EF exige
    /// tenant en contexto; en el scope de TEST no lo hay (NullTenantContext) ⇒ IgnoreQueryFilters
    /// SOLO en pruebas (el filtro de producción lo cubren los tests de aislamiento de 003).</summary>
    private static async Task<List<(Guid? TenantId, Guid? ActorId, string? EntityId, string? Diff)>> ReadAuditAsync(
        FixedfyApiFactory factory, string action)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        var records = await db.AuditLogs
            .IgnoreQueryFilters()
            .Where(record => record.Action == action)
            .ToListAsync();

        return records
            .Select(record => (record.TenantId, record.ActorId, record.EntityId, record.Diff))
            .ToList();
    }
}
