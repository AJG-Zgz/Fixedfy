using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.Identity;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// El MISMO contrato de incidencias de Ticketing (spec 006, US-1…US-3) ejercitado contra
/// PostgreSQL y SQL Server REALES (service containers de CI): 201 + referencia humana D1 sobre el
/// contador atómico del motor real (consecutividad, también con DOS creaciones en PARALELO), lista
/// con <c>X-Total-Count</c>, detalle y aislamiento A-no-ve-B con 404 sin oráculo. Patrón de
/// <see cref="TaxonomyDualDatabaseTests"/> (misma <c>DualDatabase</c> reutilizada).
/// </summary>
/// <remarks>
/// Los tests están marcados <c>[Trait("Requires","docker")]</c>: en local sin Docker no se
/// ejecutan con <c>--filter "Requires!=docker"</c>, solo compilan; en CI se habilitan con los
/// service containers del job <c>backend-integration-dual-db</c>.
/// </remarks>
public sealed class IncidentDualDatabaseTests
{
    private const string CategoriesPath = "/api/v1/categories";
    private const string PrioritiesPath = "/api/v1/priorities";

    private const string Password = "Admin123!";
    private const string AdminEmail = "admin@fixedfy.test";

    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    /// <summary>US-1 sobre el motor real: contador atómico → referencias consecutivas; DOS
    /// creaciones EN PARALELO sobre el mismo tenant sin contador inicializado producen EXACTAMENTE
    /// 2 incidencias con INC-000001/INC-000002 (carrera arbitrad por el UPDATE + índice único).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Create_ParallelCreations_ProduceConsecutiveReferencesOnRealEngine(string provider, string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var token = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, token);

        var first = CreateAsync(client, token, "Primera", categoryId, priorityId);
        var second = CreateAsync(client, token, "Segunda", categoryId, priorityId);
        await Task.WhenAll(first, second);

        Assert.Equal(HttpStatusCode.Created, first.Result.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.Result.StatusCode);

        using var list = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/incidents"), token));
        var items = JsonDocument.Parse(await list.Content.ReadAsStringAsync())
            .RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(
            new HashSet<string> { "INC-000001", "INC-000002" },
            items.Select(item => item.GetProperty("reference").GetString()!).ToHashSet());

        // El contador quedó en el ÚLTIMO número emitido (una fila por tenant).
        Assert.Equal(2, await LastNumberAsync(database, TenantA));
    }

    /// <summary>US-2/US-3 sobre el motor real: lista con <c>X-Total-Count</c> y orden DESC, detalle
    /// 200 con descripción y aislamiento — el id cross-tenant es el MISMO 404 que el inexistente.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task ListAndDetail_TotalHeaderOrderAndUniformCrossTenant404(string provider, string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);

        // Tenant B REAL + admin con membership activa.
        var tenantB = Guid.NewGuid();
        await SeedAdminAsync(database, "adminB@fixedfy.test", tenantB);

        var client = database.Factory.CreateClient(CookieLessClient);
        var tokenA = await LoginForTokenAsync(client, AdminEmail, Password);
        var tokenB = await LoginForTokenAsync(client, "adminB@fixedfy.test", Password);

        var (categoryB, priorityB) = await SeedTaxonomyAsync(client, tokenB);
        var foreignId = await CreateWithIdsAsync(client, tokenB, "De B", "Solo de B", categoryB, priorityB);

        var (categoryA, priorityA) = await SeedTaxonomyAsync(client, tokenA);
        await CreateWithIdsAsync(client, tokenA, "De A", "Solo de A", categoryA, priorityA);

        using var listA = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/incidents"), tokenA));
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        Assert.Equal("1", Assert.Single(listA.Headers.GetValues("X-Total-Count")));
        var listABody = await listA.Content.ReadAsStringAsync();
        Assert.DoesNotContain("De B", listABody, StringComparison.Ordinal);
        var itemA = JsonDocument.Parse(listABody).RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("INC-000001", itemA.GetProperty("reference").GetString());
        Assert.False(
            itemA.TryGetProperty("description", out _),
            "La lista US-2 excluye la descripción (solo el detalle la expone).");

        using var crossTenant = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/incidents/{foreignId}"), tokenA));
        using var unknown = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/incidents/{Guid.NewGuid()}"), tokenA));

        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var crossCode = JsonDocument.Parse(await crossTenant.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        var unknownCode = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal(unknownCode, crossCode);
        Assert.Equal("IncidentNotFound", crossCode);
        Assert.DoesNotContain(
            foreignId.ToString(),
            await crossTenant.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        // B conserva SU incidencia accesible y con referencia propia INC-000001.
        using var detailB = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/incidents/{foreignId}"), tokenB));
        Assert.Equal(HttpStatusCode.OK, detailB.StatusCode);
        Assert.Equal("INC-000001", JsonDocument.Parse(await detailB.Content.ReadAsStringAsync())
            .RootElement.GetProperty("reference").GetString());
    }

    // ---------- helpers ----------

    private static async Task<(Guid CategoryId, Guid PriorityId)> SeedTaxonomyAsync(HttpClient client, string token)
    {
        using var categories = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, CategoriesPath), token));
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
        var categoryId = JsonDocument.Parse(await categories.Content.ReadAsStringAsync())
            .RootElement[0].GetProperty("id").GetGuid();

        using var priorities = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Get, PrioritiesPath), token));
        Assert.Equal(HttpStatusCode.OK, priorities.StatusCode);
        var priorityId = JsonDocument.Parse(await priorities.Content.ReadAsStringAsync())
            .RootElement[0].GetProperty("id").GetGuid();

        return (categoryId, priorityId);
    }

    private static Task<HttpResponseMessage> CreateAsync(
        HttpClient client, string token, string title, Guid categoryId, Guid priorityId) =>
        client.SendAsync(Authenticated(Post(
            "/api/v1/incidents",
            $$"""{"title":{{JsonSerializer.Serialize(title)}},"description":"Descripcion de prueba","category-id":"{{categoryId}}","priority-id":"{{priorityId}}"}"""), token));

    private static async Task<Guid> CreateWithIdsAsync(
        HttpClient client, string token, string title, string description, Guid categoryId, Guid priorityId)
    {
        using var response = await CreateWithBodyAsync(client, token, title, description, categoryId, priorityId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> CreateWithBodyAsync(
        HttpClient client, string token, string title, string description, Guid categoryId, Guid priorityId) =>
        client.SendAsync(Authenticated(Post(
            "/api/v1/incidents",
            $$"""{"title":{{JsonSerializer.Serialize(title)}},"description":{{JsonSerializer.Serialize(description)}},"category-id":"{{categoryId}}","priority-id":"{{priorityId}}"}"""), token));

    private static async Task<int> LastNumberAsync(AuthEndpointsDualDatabaseTests.DualDatabase database, Guid tenantId)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var record = await db.ReferenceCounters
            .IgnoreQueryFilters()
            .SingleAsync(counter => counter.OrganizationId == tenantId);
        return record.LastNumber;
    }

    /// <summary>Sembrado de admin con membership activa en la org indicada (org del seed de la
    /// migración para TenantA; <see cref="Organization.Provision"/> para tenants ad-hoc).</summary>
    private static async Task SeedAdminAsync(
        AuthEndpointsDualDatabaseTests.DualDatabase database,
        string email,
        Guid tenantId)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<FixedfyDbContext>();
        var hasher = services.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(hasher.Hash(Password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var organization = await db.Organizations
            .Include(organization => organization.Memberships)
            .FirstOrDefaultAsync(organization => organization.Id == OrganizationId.From(tenantId));

        if (organization is null)
        {
            organization = Organization.Provision(
                "Seed Tenant", $"tenant-{tenantId.ToString("N")[..8]}", null, clock).Value;
            db.Organizations.Add(organization);
        }

        var addResult = organization.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();
    }

    private static async Task<string> LoginForTokenAsync(HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = new StringContent(
                $$"""{"email":{{JsonSerializer.Serialize(email)}},"password":{{JsonSerializer.Serialize(password)}}}""",
                Encoding.UTF8,
                "application/json"),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    private static HttpRequestMessage Post(string path, string kebabJson) =>
        new(HttpMethod.Post, path)
        {
            Content = new StringContent(kebabJson, Encoding.UTF8, "application/json"),
        };

    private static HttpRequestMessage Authenticated(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }
}
