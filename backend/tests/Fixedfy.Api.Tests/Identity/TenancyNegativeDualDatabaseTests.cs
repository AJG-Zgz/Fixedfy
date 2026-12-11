using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// T6 (spec 003, US-7/F-01/F-05): casos negativos de aislamiento contra PostgreSQL y SQL Server
/// REALES (service containers de CI, mismo patrón de <see cref="AuthEndpointsDualDatabaseTests"/>;
/// sin Testcontainers). Complementa —sin duplicar— la batería dual-BD de T5 (listado aislado y
/// PATCH cruzado 404 ya en <see cref="AuthEndpointsDualDatabaseTests"/>):
/// 1) colisión de email CRUZADA al invitar ⇒ 409 EmailNotAvailable genérico (F-01), y
/// 2) carrera CONCURRENTE de slug con el índice único como árbitro ⇒ exactamente un 201 y el otro
///    409 SlugTaken, jamás 500 (H13/F-05).
/// </remarks>
public sealed class TenancyNegativeDualDatabaseTests
{
    private const string OrganizationsPath = "/api/v1/organizations";
    private const string UsersPath = "/api/v1/users";
    private const string LoginPath = "/api/v1/auth/login";

    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    /// <summary>F-01/H9 en motores REALES: el email del admin de B, invitado por el admin de A,
    /// produce 409 EmailNotAvailable genérico sin datos de B y SIN crear filas en B.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Users_Invite_CrossTenantEmailCollision_Returns409GenericEmailNotAvailable(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        var client = database.Factory.CreateClient(CookieLessClient);

        // Dos organizaciones REALES vía provisioning (US-1), cada una con su admin fundador.
        var orgA = await client.PostAsync(OrganizationsPath, ProvisionBody("Org A", "org-a", "adminA@a.test"));
        var orgB = await client.PostAsync(OrganizationsPath, ProvisionBody("Org B", "org-b", "adminB@b.test"));
        Assert.Equal(HttpStatusCode.Created, orgA.StatusCode);
        Assert.Equal(HttpStatusCode.Created, orgB.StatusCode);
        var orgBId = (await ReadBodyAsync(orgB)).RootElement.GetProperty("id").GetGuid().ToString();

        var tokenB = await LoginForTokenAsync(client, "adminB@b.test");
        using var inviteB = await AuthenticatedPostAsync(
            client, tokenB, UsersPath,
            "{\"email\":\"userB@b.test\",\"role\":\"Agent\",\"initial-password\":\"Temporal9$\"}");
        Assert.Equal(HttpStatusCode.Created, inviteB.StatusCode);

        var tokenA = await LoginForTokenAsync(client, "adminA@a.test");

        // El admin de A intenta invitar con el EMAIL del admin de B: 409 genérico.
        using var collision = await AuthenticatedPostAsync(
            client, tokenA, UsersPath,
            "{\"email\":\"adminB@b.test\",\"role\":\"Agent\",\"initial-password\":\"Temporal9$\"}");

        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        var rawBody = await collision.Content.ReadAsStringAsync();
        Assert.Contains("EmailNotAvailable", rawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Org B", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("org-b", rawBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(orgBId, rawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("userB@b.test", rawBody, StringComparison.OrdinalIgnoreCase);

        // El directorio de B no cambió (nada se creó en la otra organización).
        using var listB = await AuthenticatedGetAsync(client, tokenB, UsersPath);
        Assert.Equal(HttpStatusCode.OK, listB.StatusCode);
        Assert.Equal("2", listB.Headers.GetValues("X-Total-Count").Single());
    }

    /// <summary>US-1/F-05/H13 en motores REALES: dos POST CONCURRENTES con el mismo slug — el
    /// índice único global arbitra: exactamente UN 201, el otro 409 SlugTaken, nunca 500.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Provision_SameSlugConcurrentRequests_ExactlyOneWinnerOther409SlugTaken(
        string provider,
        string connectionVariable)
    {
        await using var database = await AuthEndpointsDualDatabaseTests.DualDatabase.CreateAsync(
            provider, connectionVariable);
        var client = database.Factory.CreateClient(CookieLessClient);

        var first = client.PostAsync(
            OrganizationsPath,
            ProvisionBody("Carrera Uno", "carrera-slug", "uno@carrera.test"));
        var second = client.PostAsync(
            OrganizationsPath,
            ProvisionBody("Carrera Dos", "carrera-slug", "dos@carrera.test"));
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
        Assert.DoesNotContain("Carrera Uno", conflictBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Carrera Dos", conflictBody, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- helpers locales (mínimos; LoginRequest/SeedUserAsync son privados del fichero auth) ----------

    private static HttpContent ProvisionBody(string name, string slug, string email) =>
        new StringContent(
            $$"""{"organization-name":{{JsonSerializer.Serialize(name)}},"slug":{{JsonSerializer.Serialize(slug)}},"admin-email":{{JsonSerializer.Serialize(email)}},"admin-password":"S3gura!2026"}""",
            Encoding.UTF8,
            "application/json");

    private static async Task<HttpResponseMessage> AuthenticatedPostAsync(
        HttpClient client, string accessToken, string path, string jsonBody)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> AuthenticatedGetAsync(
        HttpClient client, string accessToken, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    private static async Task<string> LoginForTokenAsync(HttpClient client, string email)
    {
        using var response = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, LoginPath)
            {
                Content = JsonContent.Create(new { email, password = "S3gura!2026" }),
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    private static async Task<ProblemDocument> ReadBodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return new ProblemDocument(document.RootElement.Clone());
    }

    private sealed record ProblemDocument(JsonElement RootElement);
}
