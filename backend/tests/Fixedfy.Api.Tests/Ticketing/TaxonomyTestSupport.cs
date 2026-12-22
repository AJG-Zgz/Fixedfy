using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// Soporte compartido de los tests de integración de la taxonomía de Ticketing (spec 005, T4):
/// host REAL con SQLite en archivo temporal, admin sembrado con membership activa en el tenant
/// estable del seed (mismo patrón de <c>TwoFactorTestSupport</c>/<c>TenancyIsolationNegativeTests</c>),
/// usuarios invitados/activados POR LA API (los roles nacen del flujo real de 003) y lectura de
/// ProblemDetails. Sin Docker ni Testcontainers.
/// </summary>
internal static class TaxonomyTestSupport
{
    public const string AdminEmail = "admin@fixedfy.test";
    public const string Password = "Admin123!";
    public const string TemporalPassword = "Temporal9$";

    public static readonly Guid TenantA = DevSeedData.TenantId;

    public static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    /// <summary>
    /// Host de pruebas: BD SQLite única por test (archivo temporal), seed desactivado, Argon2
    /// rápido y rate limits de auth relajados (solo los tests de 429 los ajustan).
    /// </summary>
    public static FixedfyApiFactory CreateFactory(
        IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-taxonomy-tests");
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

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        return new FixedfyApiFactory(settings);
    }

    public static async Task MigrateAsync(FixedfyApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        await db.Database.MigrateAsync();
    }

    /// <summary>
    /// Sembrado del admin del tenant A (migración + usuario + membership activa sin gate de
    /// contraseña). Devuelve el id del usuario (útil para verificar el ActorId de la auditoría).
    /// Con <paramref name="passwordChangeRequired"/> el nace con el gate H6 pendiente.
    /// </summary>
    public static async Task<Guid> SeedAdminAsync(
        FixedfyApiFactory factory,
        string? email = AdminEmail,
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

        // DB-001: la migración ya no siembra la organización test-tenant — helper compartido.
        await TestTenantSeed.EnsureTestTenantAsync(db, clock);

        var user = User.Create(
            Email.Create(email!).Value,
            PasswordHash.CreateFromHash(hasher.Hash(Password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var organization = await db.Organizations
            .Include(organization => organization.Memberships)
            .SingleAsync(organization => organization.Id == OrganizationId.From(TenantA));

        var addResult = organization.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired, clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();

        return user.Id.Value;
    }

    /// <summary>Invita un miembro POR LA API (admin), lo activa y completa su primer cambio de
    /// contraseña: sesión plena con gate levantado y rol indicado. Devuelve su access token.</summary>
    public static async Task<string> InviteActivateAndLoginAsync(
        FixedfyApiFactory factory,
        HttpClient client,
        string adminToken,
        string email,
        string role)
    {
        using var invite = await client.SendAsync(Authenticated(new HttpRequestMessage(HttpMethod.Post, "/api/v1/users")
        {
            Content = new StringContent(
                $$"""{"email":{{Json(email)}},"role":{{Json(role)}},"initial-password":{{Json(TemporalPassword)}}}""",
                Encoding.UTF8,
                "application/json"),
        }, adminToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        using var inviteBody = JsonDocument.Parse(await invite.Content.ReadAsStringAsync());
        var memberId = inviteBody.RootElement.GetProperty("id").GetGuid().ToString();

        using var activate = await client.SendAsync(Authenticated(new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{memberId}")
        {
            Content = new StringContent("""{"status":"active"}""", Encoding.UTF8, "application/json"),
        }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var (firstToken, _) = await LoginDetailedAsync(client, email, TemporalPassword);
        using var complete = await client.SendAsync(Authenticated(new HttpRequestMessage(HttpMethod.Post, "/api/v1/me/change-password")
        {
            Content = new StringContent(
                $$"""{"current-password":{{Json(TemporalPassword)}},"new-password":"ClaveMiembro9$"}""",
                Encoding.UTF8,
                "application/json"),
        }, firstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);

        var (memberToken, gateFlag) = await LoginDetailedAsync(client, email, "ClaveMiembro9$");
        Assert.False(gateFlag);

        return memberToken;
    }

    public static async Task<string> LoginAdminAsync(FixedfyApiFactory factory)
    {
        await SeedAdminAsync(factory);
        using var factoryClient = factory.CreateClient(CookieLessClient);
        return await LoginForTokenAsync(factoryClient, AdminEmail, Password);
    }

    public static async Task<string> LoginForTokenAsync(HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password }),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("access-token").GetString()!;
    }

    public static async Task<(string AccessToken, bool PasswordChangeRequired)> LoginDetailedAsync(
        HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email, password }),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        return (
            root.GetProperty("access-token").GetString()!,
            root.GetProperty("password-change-required").GetBoolean());
    }

    /// <summary>Provisiona una SEGUNDA organización real por la API (US-1 de 003) y devuelve el
    /// token de su admin: base de los tests de aislamiento entre tenants.</summary>
    public static async Task<(Guid TenantId, string AdminToken)> ProvisionOtherTenantAsync(
        HttpClient client, string slug)
    {
        using var response = await client.PostAsync("/api/v1/organizations", new StringContent(
            $$"""{"organization-name":"Otra Organización","slug":{{Json(slug)}},"admin-email":"adminB@otra.test","admin-password":"S3gura!2026"}""",
            Encoding.UTF8,
            "application/json"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var tenantId = body.RootElement.GetProperty("id").GetGuid();

        var token = await LoginForTokenAsync(client, "adminB@otra.test", "S3gura!2026");
        return (tenantId, token);
    }

    public static HttpRequestMessage Authenticated(HttpRequestMessage request, string accessToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    public static string Json(string? value) => JsonSerializer.Serialize(value);

    // ------------------------------------------------------------------ Spec 006 (T4): incidencias

    /// <summary>Ruta base de los endpoints de incidencias (spec 006 §5).</summary>
    public const string IncidentsPath = "/api/v1/incidents";

    /// <summary>
    /// Asegura la semilla perezosa D3 de la taxonomía (GET de ambos recursos) y devuelve el
    /// PRIMER par activo (id + nombre) de cada lista: datos reales del tenant para los cuerpos
    /// de creación de incidencias (US-1).
    /// </summary>
    public static async Task<(Guid CategoryId, string CategoryName, Guid PriorityId, string PriorityName)>
        SeedTaxonomyAndGetFirstActiveAsync(HttpClient client, string accessToken)
    {
        using var categories = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories"), accessToken));
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
        var categoriesBody = JsonDocument.Parse(await categories.Content.ReadAsStringAsync()).RootElement;
        Assert.True(categoriesBody.GetArrayLength() > 0, "La semilla de categorías no produjo entradas.");

        using var priorities = await client.SendAsync(
            Authenticated(new HttpRequestMessage(HttpMethod.Get, "/api/v1/priorities"), accessToken));
        Assert.Equal(HttpStatusCode.OK, priorities.StatusCode);
        var prioritiesBody = JsonDocument.Parse(await priorities.Content.ReadAsStringAsync()).RootElement;
        Assert.True(prioritiesBody.GetArrayLength() > 0, "La semilla de prioridades no produjo entradas.");

        var category = categoriesBody[0];
        var priority = prioritiesBody[0];
        return (
            category.GetProperty("id").GetGuid(),
            category.GetProperty("name").GetString()!,
            priority.GetProperty("id").GetGuid(),
            priority.GetProperty("name").GetString()!);
    }

    /// <summary>Cuerpo kebab de <c>POST /api/v1/incidents</c> (spec 006 §5/US-1).</summary>
    public static string IncidentJson(string title, string description, Guid categoryId, Guid priorityId) => $$"""
        {"title":{{Json(title)}},"description":{{Json(description)}},"category-id":"{{categoryId}}","priority-id":"{{priorityId}}"}
        """;

    /// <summary>Crea una incidencia POR LA API y devuelve su id (assert 201 dentro).</summary>
    public static async Task<Guid> CreateIncidentAsync(
        HttpClient client,
        string accessToken,
        string title,
        string description,
        Guid categoryId,
        Guid priorityId)
    {
        using var response = await client.SendAsync(Authenticated(
            new HttpRequestMessage(HttpMethod.Post, IncidentsPath)
            {
                Content = new StringContent(
                    IncidentJson(title, description, categoryId, priorityId),
                    Encoding.UTF8,
                    "application/json"),
            }, accessToken));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Último número del contador de referencias del tenant (<c>ReferenceCounters</c>, D1). El
    /// filtro global de EF exige tenant en contexto; en el scope de TEST no lo hay
    /// (NullTenantContext) ⇒ IgnoreQueryFilters SOLO en pruebas.
    /// </summary>
    public static async Task<int?> ReadReferenceCounterLastNumberAsync(FixedfyApiFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        var record = await db.ReferenceCounters
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(counter => counter.OrganizationId == tenantId);

        return record?.LastNumber;
    }

    /// <summary>
    /// Lectura de la tabla <c>AuditLogs</c> para verificación (idéntico patrón al helper privado
    /// de <c>CategoriesEndpointsTests</c>, aquí compartido por los tests de incidencias).
    /// </summary>
    public static async Task<List<(Guid? TenantId, Guid? ActorId, string? EntityId, string? Diff)>>
        ReadAuditEntriesAsync(FixedfyApiFactory factory, string action)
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

    /// <summary>Lee el ProblemDetails (cuerpo kebab-case) de una respuesta de error.</summary>
    public static async Task<(HttpStatusCode Status, string? Code, JsonElement Body)> ReadProblemAsync(
        HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        var root = document.RootElement.Clone();
        var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        return (response.StatusCode, code, root);
    }
}
