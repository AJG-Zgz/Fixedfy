using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// Integración de INCIDENCIAS sobre el host REAL (spec 006, US-1…US-3, T4): 201 + Location +
/// cuerpo completo enriquecido (D6/D8) + auditoría <c>IncidentCreated</c> con diff sin PII +
/// referencias consecutivas del contador atómico (D1); 422 UNIFORME de taxonomía (D6, sin
/// oráculo), 400 de forma, 403 de cuota con el PROVIDER REAL denegante (AGENTS §6), 404 UNIFORME
/// de detalle (US-3), <c>X-Total-Count</c> + orden DESC + sin description en la lista (US-2),
/// aislamiento A-no-ve-B, permisos del catálogo 003 y gates heredados de 003/004. Dual-BD en
/// <see cref="IncidentDualDatabaseTests"/>.
/// </summary>
public sealed class IncidentEndpointsTests
{
    private const string CategoriesPath = "/api/v1/categories";
    private const string PrioritiesPath = "/api/v1/priorities";

    private const string Title = "Printer jammed at reception";
    private const string Description = "The device does not print since yesterday morning.";

    [Fact]
    public async Task Create_ValidBody_Returns201WithLocationFullBodyAndAudit()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminUserId = await TaxonomyTestSupport.SeedAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var adminToken = await TaxonomyTestSupport.LoginForTokenAsync(
            client, TaxonomyTestSupport.AdminEmail, TaxonomyTestSupport.Password);
        var (categoryId, categoryName, priorityId, priorityName) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, TaxonomyTestSupport.IncidentsPath)
            {
                Content = new StringContent(
                    TaxonomyTestSupport.IncidentJson(Title, Description, categoryId, priorityId),
                    Encoding.UTF8,
                    "application/json"),
            }, adminToken));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var id = body.GetProperty("id").GetGuid();

        // 201 + Location /api/v1/incidents/{id} (contrato §5; patrón de 005).
        Assert.NotNull(response.Headers.Location);
        Assert.EndsWith(
            $"/api/v1/incidents/{id}",
            response.Headers.Location!.ToString(),
            StringComparison.Ordinal);

        // Cuerpo completo US-1 con los campos EXACTOS de la spec (kebab-case).
        Assert.Equal(
            new[]
            {
                "id", "reference", "title", "description", "status", "category-id", "category-name",
                "priority-id", "priority-name", "created-by", "created-by-email", "created-at", "updated-at",
            }.OrderBy(name => name, StringComparer.Ordinal),
            body.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("INC-000001", body.GetProperty("reference").GetString()); // D1: primera del tenant
        Assert.Equal(Title, body.GetProperty("title").GetString());
        Assert.Equal(Description, body.GetProperty("description").GetString()); // Markdown cruda (D2)
        Assert.Equal("Open", body.GetProperty("status").GetString()); // D5: estado único de 006
        Assert.Equal(categoryId, body.GetProperty("category-id").GetGuid());
        Assert.Equal(categoryName, body.GetProperty("category-name").GetString()); // join vivo (D6)
        Assert.Equal(priorityId, body.GetProperty("priority-id").GetGuid());
        Assert.Equal(priorityName, body.GetProperty("priority-name").GetString());
        Assert.Equal(adminUserId, body.GetProperty("created-by").GetGuid());
        Assert.Equal(TaxonomyTestSupport.AdminEmail, body.GetProperty("created-by-email").GetString()); // D8
        Assert.False(body.GetProperty("created-at").GetString() is null);
        Assert.True(body.GetProperty("updated-at").ValueKind is JsonValueKind.Null);

        // Auditoría §9: IncidentCreated con actor/entityId y diff SIN PII (sin descripción ni email).
        var audit = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentCreated"));
        Assert.Equal(TaxonomyTestSupport.TenantA, audit.TenantId);
        Assert.Equal(adminUserId, audit.ActorId);
        Assert.Equal(id.ToString(), audit.EntityId);
        Assert.Contains("\"reference\":\"INC-000001\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains(Title, audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"categoryId\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"priorityId\"", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("since yesterday", audit.Diff, StringComparison.Ordinal); // sin descripción
        Assert.DoesNotContain(TaxonomyTestSupport.AdminEmail, audit.Diff, StringComparison.Ordinal);

        // D1: el contador quedó materializado con el número emitido.
        Assert.Equal(1, await TaxonomyTestSupport.ReadReferenceCounterLastNumberAsync(factory, TaxonomyTestSupport.TenantA));
    }

    [Fact]
    public async Task Create_TwoConsecutiveIncidents_ReferencesConsecutiveAndCounterIncremented()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        var firstId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "First incident", Description, categoryId, priorityId);
        var secondId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Second incident", Description, categoryId, priorityId);

        Assert.NotEqual(firstId, secondId);
        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminToken));
        var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement;
        var references = listBody.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("reference").GetString()!).ToList();
        Assert.Equal(new[] { "INC-000002", "INC-000001" }, references); // US-2: DESC (más nuevas primero)
        Assert.Equal(2, await TaxonomyTestSupport.ReadReferenceCounterLastNumberAsync(factory, TaxonomyTestSupport.TenantA));
        Assert.Equal(2, (await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentCreated")).Count);
    }

    /// <summary>D6/US-1: 422 UNIFORME — categoría inexistente, de otro tenant o inactiva devuelven
    /// el MISMO estado y el MISMO cuerpo (code + detail), sin oráculo de existencia cross-tenant.</summary>
    [Theory]
    [InlineData("Unknown")]
    [InlineData("CrossTenant")]
    [InlineData("Inactive")]
    public async Task Create_InvalidCategory_ReturnsIdentical422WithoutOracle(string scenario)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (_, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        Guid categoryId;
        if (scenario == "Unknown")
        {
            categoryId = Guid.NewGuid();
        }
        else if (scenario == "CrossTenant")
        {
            var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-incident-cat");
            var createdB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
                new HttpRequestMessage(HttpMethod.Post, CategoriesPath)
                {
                    Content = new StringContent("""{"name":"Categoría de B"}""", Encoding.UTF8, "application/json"),
                }, adminBToken));
            Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);
            categoryId = JsonDocument.Parse(await createdB.Content.ReadAsStringAsync())
                .RootElement.GetProperty("id").GetGuid();
        }
        else
        {
            var (seededId, _, _, _) =
                await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
            categoryId = seededId;
            using var deactivate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
                new HttpRequestMessage(HttpMethod.Patch, $"{CategoriesPath}/{seededId}")
                {
                    Content = new StringContent("""{"is-active":false}""", Encoding.UTF8, "application/json"),
                }, adminToken));
            Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        }

        var (status, code, problem) = await ReadCreateProblemAsync(
            client, adminToken, Title, Description, categoryId, priorityId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("InvalidCategory", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString())); // ES/EN
    }

    /// <summary>D6/US-1: mismo 422 uniforme para prioridades (inexistente/ajena/inactiva).</summary>
    [Theory]
    [InlineData("Unknown")]
    [InlineData("CrossTenant")]
    [InlineData("Inactive")]
    public async Task Create_InvalidPriority_ReturnsIdentical422WithoutOracle(string scenario)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, _, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        Guid priorityId;
        if (scenario == "Unknown")
        {
            priorityId = Guid.NewGuid();
        }
        else if (scenario == "CrossTenant")
        {
            var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-incident-prio");
            var createdB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
                new HttpRequestMessage(HttpMethod.Post, PrioritiesPath)
                {
                    Content = new StringContent("""{"name":"Prioridad de B","sort-order":1}""", Encoding.UTF8, "application/json"),
                }, adminBToken));
            Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);
            priorityId = JsonDocument.Parse(await createdB.Content.ReadAsStringAsync())
                .RootElement.GetProperty("id").GetGuid();
        }
        else
        {
            var (_, _, seededId, _) =
                await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
            priorityId = seededId;
            using var deactivate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
                new HttpRequestMessage(HttpMethod.Patch, $"{PrioritiesPath}/{seededId}")
                {
                    Content = new StringContent("""{"is-active":false}""", Encoding.UTF8, "application/json"),
                }, adminToken));
            Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        }

        var (status, code, problem) = await ReadCreateProblemAsync(
            client, adminToken, Title, Description, categoryId, priorityId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("InvalidPriority", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
    }

    /// <summary>US-1: forma inválida → 400 ValidationFailed (primera línea FluentValidation) con
    /// mensajes por campo kebab.</summary>
    [Theory]
    [InlineData("""{"title":"","description":"Algo","category-id":"%CAT%","priority-id":"%PRIO%"}""", "title")]
    [InlineData("""{"title":"Sin descripción","category-id":"%CAT%","priority-id":"%PRIO%"}""", "description-markdown")]
    [InlineData("""{"title":"Categoría vacía","description":"Algo","priority-id":"%PRIO%"}""", "category-id")]
    [InlineData("""{"title":"Prioridad vacía","description":"Algo","category-id":"%CAT%"}""", "priority-id")]
    public async Task Create_InvalidShape_Returns400ValidationFailed(string kebabTemplate, string expectedField)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        var json = kebabTemplate
            .Replace("%CAT%", categoryId.ToString(), StringComparison.Ordinal)
            .Replace("%PRIO%", priorityId.ToString(), StringComparison.Ordinal);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, TaxonomyTestSupport.IncidentsPath)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }, adminToken));

        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(problem.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty(expectedField, out _), $"Falta el campo '{expectedField}' en errors.");
    }

    [Fact]
    public async Task Create_DescriptionOverLimit_Returns400ValidationFailed()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        var (status, code, _) = await ReadCreateProblemAsync(
            client, adminToken, Title, new string('x', 10_001), categoryId, priorityId);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
    }

    /// <summary>Catálogo 003: Reporter y Agent (con Incident:Create/View) crean y ven el board
    /// completo (D3); el caso TenantAdmin es el flujo principal (admin seed) y no se repite aquí.</summary>
    [Theory]
    [InlineData("Reporter")]
    [InlineData("Agent")]
    public async Task Create_ActiveMemberRoles_CanCreateAndList(string role)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var memberToken = await TaxonomyTestSupport.InviteActivateAndLoginAsync(
            factory, client, adminToken, $"{role.ToLowerInvariant()}-incident@fixedfy.test", role);

        var id = await TaxonomyTestSupport.CreateIncidentAsync(
            client, memberToken, $"From {role}", Description, categoryId, priorityId);
        Assert.NotEqual(Guid.Empty, id);

        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), memberToken));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode); // D3: Reporter/Agent ven el board completo
    }

    [Fact]
    public async Task AllEndpoints_WithoutSession_Return401()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var list = await client.GetAsync(TaxonomyTestSupport.IncidentsPath);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);

        using var create = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, TaxonomyTestSupport.IncidentsPath)
        {
            Content = new StringContent("""{"title":"Anónima"}""", Encoding.UTF8, "application/json"),
        });
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);

        using var detail = await client.GetAsync($"{TaxonomyTestSupport.IncidentsPath}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, detail.StatusCode);
    }

    /// <summary>Gates heredados (003/H6): el gate del primer cambio de contraseña domina.</summary>
    [Fact]
    public async Task Create_AdminWithPasswordChangeRequired_Returns403PasswordChangeRequired()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        await TaxonomyTestSupport.SeedAdminAsync(factory, passwordChangeRequired: true);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (adminToken, gateFlag) = await TaxonomyTestSupport.LoginDetailedAsync(
            client, TaxonomyTestSupport.AdminEmail, TaxonomyTestSupport.Password);
        Assert.True(gateFlag);

        var (status, code, _) = await ReadCreateProblemAsync(
            client, adminToken, Title, Description, Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("PasswordChangeRequired", code);
    }

    /// <summary>Gates heredados (004/D8): TenantAdmin sin 2FA con obligatoriedad activa queda
    /// bloqueado en creación y lectura.</summary>
    [Fact]
    public async Task IncidentEndpoints_AdminWithoutTwoFactorWhenEnforced_Returns403TwoFactorRequired()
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

        var (status, code, _) = await ReadCreateProblemAsync(
            client, adminToken, Title, Description, Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("TwoFactorRequired", code);

        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminToken));
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        var listCode = JsonDocument.Parse(await list.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString();
        Assert.Equal("TwoFactorRequired", listCode);
    }

    /// <summary>
    /// US-1 (cuota): el hook REAL <c>IQuotaGuard</c> deniega (AGENTS §6 — composición existente
    /// <c>Billing:Enabled=true</c> + <c>Provider=Mock</c> + límite 0; el Mock solo vive en
    /// sandbox, así que es el seam de test del repo). Respuesta 403
    /// <c>{code:"QuotaExceeded"}</c> SIN consumir contador ni crear nada ni auditar.
    /// </summary>
    [Fact]
    public async Task Create_QuotaExhaustedByRealGuard_Returns403QuotaExceededWithoutSideEffects()
    {
        var billing = new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
            ["Billing:Provider"] = "Mock",
            ["Billing:Mock:MaxTicketsPerMonth"] = "0",
            ["Billing:Mock:MaxAttachmentBytes"] = "1024",
        };
        using var factory = TaxonomyTestSupport.CreateFactory(billing);
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);

        var (status, code, problem) = await ReadCreateProblemAsync(
            client, adminToken, Title, Description, categoryId, priorityId);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("QuotaExceeded", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.True(problem.TryGetProperty("trace-id", out _)); // correlación del contrato de errores

        // Sin efectos laterales: nada creado, contador NO tocado (regla 4: cuota antes del
        // contador), sin auditoría de éxito.
        Assert.Null(await TaxonomyTestSupport.ReadReferenceCounterLastNumberAsync(factory, TaxonomyTestSupport.TenantA));
        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentCreated"));
        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminToken));
        Assert.Equal(0, JsonDocument.Parse(await list.Content.ReadAsStringAsync())
            .RootElement.GetProperty("items").GetArrayLength());
    }

    // ------------------------------------------------------------------ US-2: lista

    [Fact]
    public async Task List_SinglePage_ReturnsEnvelopeTotalHeaderDescOrderAndItemsWithoutDescription()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, categoryName, priorityId, priorityName) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        for (var index = 1; index <= 3; index++)
        {
            await TaxonomyTestSupport.CreateIncidentAsync(
                client, adminToken, $"Incident {index}", Description, categoryId, priorityId);
        }

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Total-Count"), "La lista US-2 debe llevar X-Total-Count.");
        Assert.Equal("3", response.Headers.GetValues("X-Total-Count").Single());

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(
            new[] { "items", "page", "page-size" }.OrderBy(name => name, StringComparer.Ordinal),
            body.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(20, body.GetProperty("page-size").GetInt32()); // defaults US-2: 1/20

        var items = body.GetProperty("items");
        Assert.Equal(3, items.GetArrayLength());

        // US-2: orden CreatedAt DESC (más nuevas primero). Con TODAS las filas en una sola
        // página el orden del handler (T2) es determinista — incluido el desempate ordinal por
        // Reference si el reloj colisiona timestamps (probado: ticks distintos y crecientes).
        var references = items.EnumerateArray().Select(item => item.GetProperty("reference").GetString()!).ToList();
        Assert.Equal(new[] { "INC-000003", "INC-000002", "INC-000001" }, references);

        var first = items[0];
        Assert.Equal(
            new[]
            {
                "id", "reference", "title", "status", "category-id", "category-name",
                "priority-id", "priority-name", "created-by", "created-by-email", "created-at",
                "assigned-to", "assigned-to-email", // 007: ciclo de vida en la lista (spec §5)
            }.OrderBy(name => name, StringComparer.Ordinal),
            first.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.DoesNotContain("description", first.EnumerateObject().Select(property => property.Name)); // US-2
        Assert.True(first.TryGetProperty("assigned-to", out var assignedTo)); // sin asignar aún: null
        Assert.True(assignedTo.ValueKind is JsonValueKind.Null);
        Assert.Equal(string.Empty, first.GetProperty("assigned-to-email").GetString());
        Assert.Equal(categoryId, first.GetProperty("category-id").GetGuid());
        Assert.Equal(categoryName, first.GetProperty("category-name").GetString());
        Assert.Equal(priorityName, first.GetProperty("priority-name").GetString());
    }

    /// <summary>
    /// US-2 multi-página (F-01, FIXED en T3b): el repositorio (<c>EfIncidentRepository.ListPagedAsync</c>)
    /// ordena ANTES de <c>Skip</c>/<c>Take</c> por la clave portable <c>Reference</c> DESC
    /// (equivalente a «más nuevas primero» con reloj coherente: la referencia es estrictamente
    /// creciente en el orden de creación; el <c>ORDER BY</c> sobre <c>DateTimeOffset</c> no es
    /// traducible en SQLite — ver doc del repo), de modo que la pertenencia de página ya NO
    /// depende del orden físico del motor. Evidencia del defecto original (SQLite, este host):
    /// con 3 incidencias y <c>page=1&amp;pageSize=2</c> la página 1 tomaba las dos PRIMERAS filas
    /// de inserción (<c>[INC-000002, INC-000001]</c>) y <c>INC-000003</c> caía en la página 2,
    /// contradiciendo el contrato US-2 («más nuevas primero» sobre la lista completa). Ahora la
    /// página 1 DEBE devolver las dos MÁS NUEVAS <c>[INC-000003, INC-000002]</c> con
    /// <c>X-Total-Count=3</c>, y la página 2 la más antigua <c>[INC-000001]</c>. Cobertura
    /// offline equivalente a nivel de repositorio en
    /// <c>IncidentRepositorySqliteTests.ListPaged_*</c> (Infrastructure.Tests).
    /// </summary>
    [Fact]
    public async Task List_MultiPage_PreservesDescendingOrderAcrossPages()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        for (var index = 1; index <= 3; index++)
        {
            await TaxonomyTestSupport.CreateIncidentAsync(
                client, adminToken, $"Incident {index}", Description, categoryId, priorityId);
        }

        using var firstPage = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}?page=1&pageSize=2"),
            adminToken));

        Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
        Assert.Equal("3", Assert.Single(firstPage.Headers.GetValues("X-Total-Count")));

        var firstPageReferences = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync())
            .RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("reference").GetString()!).ToList();
        Assert.Equal(new[] { "INC-000003", "INC-000002" }, firstPageReferences);

        using var secondPage = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}?page=2&pageSize=2"),
            adminToken));

        Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
        Assert.Equal("3", Assert.Single(secondPage.Headers.GetValues("X-Total-Count")));

        var secondPageReferences = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync())
            .RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("reference").GetString()!).ToList();
        Assert.Equal(new[] { "INC-000001" }, secondPageReferences);
    }

    /// <summary>US-2: límites de paginación — página ≥1, pageSize 1..100 (defaults 1/20).</summary>
    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("page=abc")]
    public async Task List_PaginationOutOfRange_Returns400ValidationFailed(string queryString)
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}?{queryString}"),
            adminToken));

        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
    }

    /// <summary>US-2 (aislamiento obligatorio): A jamás ve incidencias de B, ni en el cuerpo ni
    /// en X-Total-Count.</summary>
    [Fact]
    public async Task List_TenantADoesNotSeeTenantBIncidents()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Incident of A", Description, categoryId, priorityId);

        var (tenantB, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-incidentes");
        var (categoryB, _, priorityB, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminBToken);
        await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminBToken, "Incident of B", Description, categoryB, priorityB);

        using var listA = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminToken));
        var listABody = await listA.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        Assert.DoesNotContain("Incident of B", listABody, StringComparison.Ordinal);
        Assert.Equal("1", responseHeader(listA, "X-Total-Count"));

        using var listB = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminBToken));
        var listBBody = JsonDocument.Parse(await listB.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("1", responseHeader(listB, "X-Total-Count")); // B solo ve lo SUYO
        Assert.Equal("Incident of B", listBBody.GetProperty("items")[0].GetProperty("title").GetString());

        static string responseHeader(HttpResponseMessage response, string name)
            => Assert.Single(response.Headers.GetValues(name));
    }

    // ------------------------------------------------------------------ US-3: detalle

    [Fact]
    public async Task Detail_ExistingIncident_Returns200WithFullBody()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, categoryName, priorityId, priorityName) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var id = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, Title, Description, categoryId, priorityId);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{id}"), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal("INC-000001", body.GetProperty("reference").GetString());
        Assert.Equal(Description, body.GetProperty("description").GetString()); // US-3: cuerpo completo
        Assert.Equal(categoryName, body.GetProperty("category-name").GetString());
        Assert.Equal(priorityName, body.GetProperty("priority-name").GetString());
        Assert.Equal(TaxonomyTestSupport.AdminEmail, body.GetProperty("created-by-email").GetString()); // D8
    }

    /// <summary>T4c (spec 007): el detalle expone el email del asignado (join en lectura, D8) —
    /// incidente SIN asignar → <c>assigned-to-email</c> presente pero <c>null</c> (no cadena
    /// vacía, no ausente): el panel de asignación de T5/T6 distingue "sin asignar" del dato.</summary>
    [Fact]
    public async Task Detail_UnassignedIncident_AssignedToEmailIsNull()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var id = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, Title, Description, categoryId, priorityId);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{id}"), adminToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.True(body.TryGetProperty("assigned-to-email", out var assignedToEmail));
        Assert.Equal(JsonValueKind.Null, assignedToEmail.ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("assigned-to").ValueKind);
    }

    [Fact]
    public async Task Detail_UnknownId_Returns404IncidentNotFound()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{Guid.NewGuid()}"),
            adminToken));

        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("IncidentNotFound", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString())); // ES/EN
    }

    /// <summary>US-3 (sin oráculo): el id de OTRO tenant es el MISMO 404 que un id inexistente —
    /// mismo estado, mismo código y mismo detail; el cuerpo jamás revela la existencia ajena.</summary>
    [Fact]
    public async Task Detail_CrossTenantId_ReturnsIdentical404AsUnknownId()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-detalle");
        var (categoryB, _, priorityB, _) =
            await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminBToken);
        var foreignId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminBToken, "Incident of B", Description, categoryB, priorityB);

        using var crossTenant = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{foreignId}"), adminToken));
        using var unknown = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{Guid.NewGuid()}"), adminToken));

        var (crossStatus, crossCode, crossProblem) = await TaxonomyTestSupport.ReadProblemAsync(crossTenant);
        var (unknownStatus, unknownCode, unknownProblem) = await TaxonomyTestSupport.ReadProblemAsync(unknown);
        Assert.Equal(HttpStatusCode.NotFound, crossStatus);
        Assert.Equal(HttpStatusCode.NotFound, unknownStatus);
        Assert.Equal("IncidentNotFound", crossCode);
        Assert.Equal(unknownCode, crossCode);
        Assert.Equal(unknownProblem.GetProperty("detail").GetString(), crossProblem.GetProperty("detail").GetString());
        Assert.DoesNotContain(
            foreignId.ToString(),
            await crossTenant.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    // ---------- helpers ----------

    private static async Task<(HttpStatusCode Status, string? Code, JsonElement Body)> ReadCreateProblemAsync(
        HttpClient client,
        string accessToken,
        string title,
        string description,
        Guid categoryId,
        Guid priorityId)
    {
        using var response = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, TaxonomyTestSupport.IncidentsPath)
            {
                Content = new StringContent(
                    TaxonomyTestSupport.IncidentJson(title, description, categoryId, priorityId),
                    Encoding.UTF8,
                    "application/json"),
            }, accessToken));

        return await TaxonomyTestSupport.ReadProblemAsync(response);
    }
}
