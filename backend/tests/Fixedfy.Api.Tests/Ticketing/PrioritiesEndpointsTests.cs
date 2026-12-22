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
/// Integración de PRIORIDADES de taxonomía sobre el host REAL (spec 005, US-1…US-4, T4): misma
/// batería que categorías con <c>sort-order</c> (1..100) en lugar de descripción; orden de
/// presentación <c>sort-order</c> y nombre; semilla D3 independiente (4 prioridades de D5).
/// </summary>
public sealed class PrioritiesEndpointsTests
{
    private const string PrioritiesPath = "/api/v1/priorities";

    [Fact]
    public async Task List_EmptyTenant_SeedsFourDefaultsAndReturnsThemWithSeedAudited()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(
            TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get, PrioritiesPath), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(4, body.GetArrayLength());

        // D5: Baja(1), Media(2), Alta(3), Crítica(4) — orden de presentación sort-order, luego nombre.
        var expected = new[] { ("Baja", 1), ("Media", 2), ("Alta", 3), ("Crítica", 4) };
        var actual = body.EnumerateArray()
            .Select(item => (item.GetProperty("name").GetString()!, item.GetProperty("sort-order").GetInt32()))
            .ToList();
        Assert.Equal(expected, actual);

        Assert.True(body[0].GetProperty("is-active").GetBoolean());
        Assert.Equal(
            new[] { "id", "name", "sort-order", "is-active", "created-at" }
                .OrderBy(name => name, StringComparer.Ordinal),
            body[0].EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        // US-1 (§9): la semilla de prioridades se audita con la acción agregada propia.
        Assert.Equal(1, await CountAuditAsync(factory, action: "TaxonomySeeded", entity: "Priority"));
    }

    /// <summary>US-1: la semilla de prioridades es INDEPENDIENTE de la de categorías — un tenant
    /// con categorías (sin prioridades) siembra aquí las 4 prioridades.</summary>
    [Fact]
    public async Task List_TenantWithCategoriesButNoPriorities_SeedsPrioritiesIndependently()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        // Las categorías se siembran primero (5 entradas), pero NO cuentan como prioridades.
        using var categories = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories"), adminToken));
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, PrioritiesPath), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(4, body.GetArrayLength());
        Assert.Equal(1, await CountAuditAsync(factory, action: "TaxonomySeeded", entity: "Priority"));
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
            Post(PrioritiesPath, """{"name":"Urgente","sort-order":5}"""), adminToken));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Urgente", body.GetProperty("name").GetString());
        Assert.Equal(5, body.GetProperty("sort-order").GetInt32());
        Assert.True(body.GetProperty("is-active").GetBoolean());

        Assert.NotNull(response.Headers.Location);
        Assert.EndsWith($"/api/v1/priorities/{id}", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        var audit = Assert.Single(await ReadAuditAsync(factory, action: "PriorityCreated"));
        Assert.Equal(TaxonomyTestSupport.TenantA, audit.TenantId);
        Assert.Equal(adminUserId, audit.ActorId);
        Assert.Equal(id.ToString(), audit.EntityId);
        // BE-AUD-01 (017): el nombre es TEXTO LIBRE del usuario — el diff lleva su LONGITUD
        // (patrón bodyLength) y JAMÁS el contenido.
        Assert.Contains("\"nameLength\":7", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("Urgente", audit.Diff, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_SortOrderOutOfBounds_Returns400ValidationFailed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        foreach (var invalid in new[] { "0", "101", "-1" })
        {
            using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
                Post(PrioritiesPath, $$"""{"name":"Fuera de rango","sort-order":{{invalid}}}"""), adminToken));

            var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("ValidationFailed", code);
        }
    }

    [Theory]
    [InlineData("Urgente", "Urgente")] // exacto
    [InlineData("Urgente", "URGENTE")] // insensible a mayúsculas (mismo NameKey)
    public async Task Create_DuplicateName_Returns409PriorityDuplicateName(
        string existingName,
        string attemptedName)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var first = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, $$"""{"name":{{TaxonomyTestSupport.Json(existingName)}},"sort-order":7}"""), adminToken));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var second = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, $$"""{"name":{{TaxonomyTestSupport.Json(attemptedName)}},"sort-order":8}"""), adminToken));

        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(second);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("PriorityDuplicateName", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));

        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, PrioritiesPath), adminToken));
        var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, body.GetArrayLength()); // nada se creó
    }

    [Fact]
    public async Task Patch_PartialBody_UpdatesFieldsAndAudits()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var priorityId = await CreatePriorityAsync(client, adminToken, "Normal", 5);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{PrioritiesPath}/{priorityId}", """{"sort-order":9,"is-active":false}"""), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Normal", body.GetProperty("name").GetString()); // ausente: sin cambio
        Assert.Equal(9, body.GetProperty("sort-order").GetInt32());
        Assert.False(body.GetProperty("is-active").GetBoolean());

        var audit = Assert.Single(await ReadAuditAsync(factory, action: "PriorityUpdated"));
        Assert.Contains("\"previous\":5", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"current\":9", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"previous\":true", audit.Diff, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_EmptyBody_Returns400ValidationFailed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var priorityId = await CreatePriorityAsync(client, adminToken, "Normal", 5);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{PrioritiesPath}/{priorityId}", "{}"), adminToken));

        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
    }

    /// <summary>US-4: 404 UNIFORME para id inexistente y cross-tenant (sin oráculo).</summary>
    [Fact]
    public async Task Patch_UnknownAndCrossTenantId_ReturnIdentical404PriorityNotFound()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-prioridades");
        using var createdB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, """{"name":"Prioridad de B","sort-order":1}"""), adminBToken));
        Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);
        var foreignId = JsonDocument.Parse(await createdB.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var crossTenant = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{PrioritiesPath}/{foreignId}", """{"name":"Pirateada"}"""), adminToken));
        using var unknown = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Patch($"{PrioritiesPath}/{Guid.NewGuid()}", """{"name":"Pirateada"}"""), adminToken));

        var crossBody = await crossTenant.Content.ReadAsStringAsync();
        var unknownBody = await unknown.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("PriorityNotFound", crossBody, StringComparison.Ordinal);
        Assert.Equal(
            JsonDocument.Parse(unknownBody).RootElement.GetProperty("code").GetString(),
            JsonDocument.Parse(crossBody).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain(foreignId.ToString(), crossBody, StringComparison.Ordinal);
    }

    /// <summary>US-2: el orden de presentación es <c>sort-order</c> y, en empates, nombre; y el
    /// listado de A jamás contiene entradas de B (aislamiento obligatorio).</summary>
    [Fact]
    public async Task List_OrdersBySortOrderThenNameAndIsolatesTenants()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        // Tenant B siembra y añade las suyas: A no debe verlas.
        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-orden");
        using var createdB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, """{"name":"Solo de B","sort-order":1}"""), adminBToken));
        Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);

        // A ya no está vacía de prioridades si GET de B sembró... (B sembró para B; A sigue vacía
        // hasta SU primer GET). Creamos en A antes del GET para que no se siembre.
        await CreatePriorityAsync(client, adminToken, "Normal", 2);
        await CreatePriorityAsync(client, adminToken, "Baja", 2); // empate con Normal → nombre manda
        await CreatePriorityAsync(client, adminToken, "Crítica", 1);

        using var listA = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, PrioritiesPath), adminToken));
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        var listABody = await listA.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Solo de B", listABody, StringComparison.Ordinal);

        var names = JsonDocument.Parse(listABody).RootElement
            .EnumerateArray()
            .Select(item => item.GetProperty("name").GetString()!)
            .ToList();
        Assert.Equal(new[] { "Crítica", "Baja", "Normal" }, names); // sort-order 1, luego nombre
    }

    /// <summary>US-3 (condición ratificada de T2): sin <c>Tenant:Configure</c> → 403 en mutaciones
    /// de prioridades; la lectura sigue permitida para el flujo de 006.</summary>
    [Fact]
    public async Task Mutations_AgentWithoutPermission_Return403WhileReadStaysAllowed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        var memberToken = await TaxonomyTestSupport.InviteActivateAndLoginAsync(
            factory, client, adminToken, "agent-priority@fixedfy.test", "Agent");

        using var read = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, PrioritiesPath), memberToken));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        using var create = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, """{"name":"No permitida","sort-order":1}"""), memberToken));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        var code = JsonDocument.Parse(await create.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal("Forbidden", code);
    }

    [Fact]
    public async Task Mutations_WithoutSession_Return401()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var list = await client.GetAsync(PrioritiesPath);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);

        using var create = await client.SendAsync(Post(PrioritiesPath, """{"name":"Anónima","sort-order":1}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    /// <summary>Gates heredados (003/H6): primer cambio de contraseña pendiente → 403 del gate
    /// (precede al permiso, D7).</summary>
    [Fact]
    public async Task Create_AdminWithPasswordChangeRequired_Returns403PasswordChangeRequired()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        await TaxonomyTestSupport.SeedAdminAsync(factory, passwordChangeRequired: true);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (adminToken, gateFlag) = await TaxonomyTestSupport.LoginDetailedAsync(
            client, TaxonomyTestSupport.AdminEmail, TaxonomyTestSupport.Password);
        Assert.True(gateFlag);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, """{"name":"Bloqueada","sort-order":1}"""), adminToken));

        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("PasswordChangeRequired", code);
    }

    /// <summary>Gates heredados (004/D8): TenantAdmin sin 2FA con flag obligatorio → 403
    /// TwoFactorRequired en lecturas y mutaciones.</summary>
    [Fact]
    public async Task Create_AdminWithoutTwoFactorWhenEnforced_Returns403TwoFactorRequired()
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

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, """{"name":"Bloqueada 2FA","sort-order":1}"""), adminToken));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var code = JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal("TwoFactorRequired", code);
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

    private static async Task<Guid> CreatePriorityAsync(
        HttpClient client, string adminToken, string name, int sortOrder)
    {
        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            Post(PrioritiesPath, $$"""{"name":{{TaxonomyTestSupport.Json(name)}},"sort-order":{{sortOrder}}}"""), adminToken));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<int> CountAuditAsync(FixedfyApiFactory factory, string action, string? entity = null)
        => (await ReadAuditAsync(factory, action, entity)).Count;

    private static async Task<List<(Guid? TenantId, Guid? ActorId, string? EntityId, string? Diff)>> ReadAuditAsync(
        FixedfyApiFactory factory, string action, string? entity = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        // IgnoreQueryFilters SOLO en pruebas: el scope de test no resuelve tenant (NullTenantContext).
        var records = entity is null
            ? await db.AuditLogs.IgnoreQueryFilters().Where(record => record.Action == action).ToListAsync()
            : await db.AuditLogs.IgnoreQueryFilters()
                .Where(record => record.Action == action && record.Entity == entity)
                .ToListAsync();

        return records
            .Select(record => (record.TenantId, record.ActorId, record.EntityId, record.Diff))
            .ToList();
    }
}
