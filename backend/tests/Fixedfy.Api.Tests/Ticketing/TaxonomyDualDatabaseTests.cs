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
/// El MISMO contrato de taxonomía de Ticketing (spec 005, T4) ejercitado contra PostgreSQL y
/// SQL Server REALES (service containers de CI): semilla perezosa D3 al primer GET, 409 del
/// ÍNDICE ÚNICO REAL (sin precomprobación que lo esconda), PATCH y aislamiento A-no-ve-B con
/// 404 sin oráculo. Patrón de <see cref="AuthEndpointsDualDatabaseTests"/> y su
/// <c>DualDatabase</c> (reutilizada, mismo proyecto).
/// </summary>
/// <remarks>
/// Los tests están marcados <c>[Trait("Requires","docker")]</c>: en local sin Docker no se
/// ejecutan con <c>--filter "Requires!=docker"</c>, solo compilan; en CI se habilitan con los
/// service containers del job <c>backend-integration-dual-db</c>.
/// </remarks>
public sealed class TaxonomyDualDatabaseTests
{
    private const string CategoriesPath = "/api/v1/categories";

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

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task List_EmptyTenant_SeedsFiveDefaultsOnRealEngine(string provider, string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var token = await LoginForTokenAsync(client, AdminEmail, Password);

        using var response = await client.SendAsync(Authenticated(Get(CategoriesPath), token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(5, body.GetArrayLength());
        var names = body.EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToList();
        Assert.Equal(
            new[] { "Cuentas y accesos", "Hardware", "Otro", "Redes y conectividad", "Software" },
            names);
    }

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Create_DuplicateName_Returns201Then409ByRealUniqueIndex(string provider, string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var token = await LoginForTokenAsync(client, AdminEmail, Password);

        using var first = await client.SendAsync(Authenticated(
            Post(CategoriesPath, """{"name":"Impresoras","description":"Primera"}"""), token));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // El árbitro es el índice único (OrganizationId, NameKey) REAL del motor: mismo NameKey
        // con mayúsculas distintas ⇒ 409 CategoryDuplicateName (precomprobación + índice).
        using var second = await client.SendAsync(Authenticated(
            Post(CategoriesPath, """{"name":"IMPRESORAS"}"""), token));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("CategoryDuplicateName", problem.GetProperty("code").GetString());

        // Nada se creó dos veces: el listado sigue con UNA sola entrada.
        using var list = await client.SendAsync(Authenticated(Get(CategoriesPath), token));
        var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, listBody.GetArrayLength());
    }

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Patch_PartialUpdate_DeactivateAndReactivate_HoldOnRealEngine(string provider, string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var token = await LoginForTokenAsync(client, AdminEmail, Password);

        using var created = await client.SendAsync(Authenticated(
            Post(CategoriesPath, """{"name":"Redes"}"""), token));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var deactivate = await client.SendAsync(Authenticated(
            Patch($"{CategoriesPath}/{id}", """{"is-active":false}"""), token));
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        Assert.False(JsonDocument.Parse(await deactivate.Content.ReadAsStringAsync())
            .RootElement.GetProperty("is-active").GetBoolean());

        using var reactivate = await client.SendAsync(Authenticated(
            Patch($"{CategoriesPath}/{id}", """{"is-active":true}"""), token));
        Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);
        Assert.True(JsonDocument.Parse(await reactivate.Content.ReadAsStringAsync())
            .RootElement.GetProperty("is-active").GetBoolean());

        // El renombrado recalcula NameKey y revalida unicidad en el motor real (200 sin conflicto).
        using var rename = await client.SendAsync(Authenticated(
            Patch($"{CategoriesPath}/{id}", """{"name":"Redes y conectividad"}"""), token));
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
    }

    /// <summary>Aislamiento real en el motor: A no ve entradas de B y PATCH cross-tenant es el
    /// MISMO 404 que un id inexistente (sin oráculo de existencia, US-4).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Isolation_TenantADoesNotSeeTenantB_AndCrossTenantPatchIsUniform404(string provider, string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);

        // Tenant B REAL (org nueva con su propio id) + admin con membership activa.
        var tenantB = Guid.NewGuid();
        await SeedAdminAsync(database, "adminB@fixedfy.test", tenantB);

        var client = database.Factory.CreateClient(CookieLessClient);
        var tokenA = await LoginForTokenAsync(client, AdminEmail, Password);
        var tokenB = await LoginForTokenAsync(client, "adminB@fixedfy.test", Password);

        using var createdB = await client.SendAsync(Authenticated(
            Post(CategoriesPath, """{"name":"Solo de B"}"""), tokenB));
        Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);
        var foreignId = JsonDocument.Parse(await createdB.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var listA = await client.SendAsync(Authenticated(Get(CategoriesPath), tokenA));
        var listABody = await listA.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        Assert.DoesNotContain("Solo de B", listABody, StringComparison.Ordinal);

        using var crossTenant = await client.SendAsync(Authenticated(
            Patch($"{CategoriesPath}/{foreignId}", """{"name":"Pirateada"}"""), tokenA));
        using var unknown = await client.SendAsync(Authenticated(
            Patch($"{CategoriesPath}/{Guid.NewGuid()}", """{"name":"Pirateada"}"""), tokenA));

        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var crossCode = JsonDocument.Parse(await crossTenant.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        var unknownCode = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal(unknownCode, crossCode);
        Assert.Equal("CategoryNotFound", crossCode);
        Assert.DoesNotContain(foreignId.ToString(), await crossTenant.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ---------- helpers ----------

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

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, path);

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

    private static HttpRequestMessage Authenticated(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }
}
