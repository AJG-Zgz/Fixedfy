using System.Net;
using System.Reflection;
using System.Text.Json;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Swagger;

/// <summary>
/// Test guardián del hallazgo H-01 (spec 005, informe de T5): el documento
/// <c>/swagger/v1/swagger.json</c> servido por el host REAL debe declarar las propiedades de los
/// contratos de taxonomía con los nombres EXACTOS que el runtime serializa (convención kebab del
/// <see cref="JsonSetup"/> global) y aplicar los ejemplos del <c>TaxonomyExamplesSchemaFilter</c>
/// sobre esas claves. Complementariamente verifica la consistencia del mismo naming en los
/// contratos de 002–004 (auth/tenancy) y los operationIds camel de taxonomía (estilo del
/// api-client generado desde el fixture determinista).
/// </summary>
public sealed class TaxonomySwaggerContractTests
{
    /// <summary>Los 6 contratos del delta ticketing-taxonomy (spec 005 §5) + los 4 del delta
    /// ticketing-create-incident (spec 006 T4: cuerpo de creación, detalle, item de lista y
    /// envoltorio de paginación).</summary>
    private static readonly Type[] TaxonomyContracts =
    [
        typeof(CreateCategoryRequest),
        typeof(UpdateCategoryRequest),
        typeof(CategoryResponse),
        typeof(CreatePriorityRequest),
        typeof(UpdatePriorityRequest),
        typeof(PriorityResponse),
        typeof(CreateIncidentRequest),
        typeof(IncidentResponse),
        typeof(IncidentListItemResponse),
        typeof(IncidentListResponse),
    ];

    /// <summary>
    /// Contratos serializados de 002–004 ya presentes en el documento: el naming kebab del
    /// documento debe coincidir property a property con la forma que el runtime serializa.
    /// </summary>
    private static readonly Type[] NamingGuardContracts =
    [
        typeof(LoginRequest),
        typeof(AuthResponse),
        typeof(TwoFactorChallengeResponse),
        typeof(TwoFactorVerifyRequest),
        typeof(TwoFactorCodeRequest),
        typeof(TwoFactorDisableRequest),
        typeof(TwoFactorSetupResponse),
        typeof(RecoveryCodesResponse),
        typeof(ProvisionOrganizationRequest),
        typeof(ProvisionOrganizationResponse),
        typeof(InviteUserRequest),
        typeof(InviteUserResponse),
        typeof(ManageUserRequest),
        typeof(ManageUserResponse),
        typeof(UserListItemResponse),
        typeof(ChangeOwnPasswordRequest),
    ];

    public static TheoryData<string, Type> Contracts => BuildTheoryData();

    [Theory]
    [MemberData(nameof(Contracts))]
    public async Task SwaggerJson_DeclaresPropertyNamesExactlyAsRuntimeSerializes(string schemaName, Type contractType)
    {
        using var document = await GetSwaggerDocumentAsync();

        var schema = document.RootElement
            .GetProperty("components").GetProperty("schemas")
            .EnumerateObject().FirstOrDefault(property => property.Name == schemaName);
        Assert.True(
            schema.Value.ValueKind != JsonValueKind.Undefined,
            $"El documento no contiene el schema '{schemaName}'.");

        var documented = schema.Value.GetProperty("properties")
            .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);

        // La fuente de autoridad del naming es la MISMA política que serializa el runtime: la
        // política del JsonSetup global aplicada a los miembros públicos del contrato.
        var runtime = contractType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => JsonSetup.Naming.ConvertName(property.Name))
            .ToHashSet(StringComparer.Ordinal);

        var missingInDocument = runtime.Except(documented).ToList();
        var unknownInDocument = documented.Except(runtime).ToList();

        Assert.True(
            missingInDocument.Count == 0,
            $"El schema '{schemaName}' omite propiedades del contrato (forma runtime): {string.Join(", ", missingInDocument)}.");
        Assert.True(
            unknownInDocument.Count == 0,
            $"El schema '{schemaName}' declara propiedades con nombres divergentes del runtime (¿camelCase?): {string.Join(", ", unknownInDocument)}.");
    }

    [Fact]
    public async Task TaxonomyExamples_AreAnchoredOnKebabKeys()
    {
        using var document = await GetSwaggerDocumentAsync();
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        // description/name de los cuerpos y respuestas, y los claves multi-palabra del runtime.
        AssertExample(schemas, "CreateCategoryRequest", "name", expectedExample: "Hardware");
        AssertExample(schemas, "CreateCategoryRequest", "description", expectedExample: "Averías físicas de equipos");
        AssertExample(schemas, "CategoryResponse", "is-active", expectedExample: "true");
        AssertExample(schemas, "CategoryResponse", "created-at", expectedExample: "2026-12-16T10:00:00Z");
        AssertExample(schemas, "CreatePriorityRequest", "sort-order", expectedExample: "2");
        AssertExample(schemas, "UpdatePriorityRequest", "sort-order", expectedExample: "2");
        AssertExample(schemas, "PriorityResponse", "sort-order", expectedExample: "2");

        // Spec 006 (T4): los ejemplos de incidencias anclan en la MISMA forma kebab.
        AssertExample(schemas, "CreateIncidentRequest", "category-id", expectedExample: "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
        AssertExample(schemas, "CreateIncidentRequest", "priority-id", expectedExample: "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
        AssertExample(schemas, "CreateIncidentRequest", "description", expectedExample: "El equipo no imprime desde ayer; **probado** con otro cable.");
        AssertExample(schemas, "IncidentResponse", "reference", expectedExample: "INC-000001");
        AssertExample(schemas, "IncidentResponse", "created-by-email", expectedExample: "reporter@fixedfy.test");
        AssertExample(schemas, "IncidentListItemResponse", "reference", expectedExample: "INC-000001");
        AssertExample(schemas, "IncidentListItemResponse", "created-by-email", expectedExample: "reporter@fixedfy.test");
        AssertExample(schemas, "IncidentListResponse", "page-size", expectedExample: "20");
    }

    [Fact]
    public async Task TaxonomyCreateOperations_DeclareLocationHeaderAndUnauthorized()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        var createdCategories = paths.GetProperty("/api/v1/categories").GetProperty("post");
        AssertLocationHeader(createdCategories, "/api/v1/categories/{id}");
        AssertUnauthorized(createdCategories);

        var createdPriorities = paths.GetProperty("/api/v1/priorities").GetProperty("post");
        AssertLocationHeader(createdPriorities, "/api/v1/priorities/{id}");
        AssertUnauthorized(createdPriorities);

        // Spec 006 (T4): la mutación de incidencias declara el MISMO patrón (201 + Location, 401).
        var createdIncidents = paths.GetProperty("/api/v1/incidents").GetProperty("post");
        AssertLocationHeader(createdIncidents, "/api/v1/incidents/{id}");
        AssertUnauthorized(createdIncidents);
    }

    [Fact]
    public async Task TaxonomyPatchOperations_DeclareUnauthorized()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        AssertUnauthorized(paths.GetProperty("/api/v1/categories/{id}").GetProperty("patch"));
        AssertUnauthorized(paths.GetProperty("/api/v1/priorities/{id}").GetProperty("patch"));
    }

    [Fact]
    public async Task TaxonomyOperations_ExposeCamelOperationIds()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        var operationIds = paths.EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject(), (_, operation) => operation.Value.GetProperty("operationId").GetString())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var expected in new[]
                 {
                     "listCategories", "createCategory", "updateCategory",
                     "listPriorities", "createPriority", "updatePriority",
                     "listIncidents", "createIncident", "getIncident",
                 })
        {
            Assert.Contains(expected, operationIds);
        }
    }

    private static async Task<JsonDocument> GetSwaggerDocumentAsync()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.DevelopmentEnvironment);
        var response = await factory.CreateClient().GetAsync(OpenApiSetup.DocumentPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static void AssertExample(JsonElement schemas, string schemaName, string propertyName, string expectedExample)
    {
        var property = schemas.GetProperty(schemaName).GetProperty("properties").GetProperty(propertyName);
        Assert.True(
            property.TryGetProperty("example", out var example) && example.GetString() == expectedExample,
            $"El schema '{schemaName}' no ancla el ejemplo de '{propertyName}' (kebab).");
        Assert.True(
            property.TryGetProperty("description", out var description) && description.GetString() is { Length: > 0 },
            $"El schema '{schemaName}' no ancla la descripción de '{propertyName}' (kebab).");
    }

    private static void AssertLocationHeader(JsonElement operation, string expectedDescriptionSuffix)
    {
        var headers = operation.GetProperty("responses").GetProperty("201").GetProperty("headers");
        var location = headers.EnumerateObject().FirstOrDefault(header => header.Name == "Location");
        Assert.True(
            location.Value.ValueKind != JsonValueKind.Undefined,
            "El 201 de taxonomía no declara la cabecera 'Location'.");
        Assert.True(
            location.Value.GetProperty("description").GetString()!.EndsWith(expectedDescriptionSuffix, StringComparison.Ordinal),
            $"La cabecera 'Location' no documenta la ruta del recurso creado (esperado …{expectedDescriptionSuffix}).");
    }

    private static void AssertUnauthorized(JsonElement operation)
    {
        var unauthorized = operation.GetProperty("responses").EnumerateObject()
            .FirstOrDefault(response => response.Name == "401");
        Assert.True(
            unauthorized.Value.ValueKind != JsonValueKind.Undefined,
            "La mutación de taxonomía no declara el 401.");

        var problem = unauthorized.Value.GetProperty("content").EnumerateObject()
            .FirstOrDefault(content => content.Name == "application/problem+json");
        Assert.True(
            problem.Value.ValueKind != JsonValueKind.Undefined,
            "El 401 documentado no declara application/problem+json.");
    }

    private static TheoryData<string, Type> BuildTheoryData()
    {
        var data = new TheoryData<string, Type>();
        foreach (var contractType in TaxonomyContracts)
        {
            data.Add(contractType.Name, contractType);
        }

        foreach (var contractType in NamingGuardContracts)
        {
            data.Add(contractType.Name, contractType);
        }

        return data;
    }
}
