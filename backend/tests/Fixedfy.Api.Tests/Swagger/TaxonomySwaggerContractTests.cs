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
/// api-client generado desde el fixture determinista). Spec 006 T8 (deudas H-05a/H-05b de 005):
/// además verifica los operationIds camel de TODOS los contratos 002–004 (sin regresión Pascal)
/// y las respuestas declarativas Location/401 de las mutaciones de /users (003).
/// </summary>
public sealed class TaxonomySwaggerContractTests
{
    /// <summary>Los 6 contratos del delta ticketing-taxonomy (spec 005 §5) + los 4 del delta
    /// ticketing-create-incident (spec 006 T4: cuerpo de creación, detalle, item de lista y
    /// envoltorio de paginación) + los 8 del ciclo de vida (spec 007 T4a: 3 cuerpos de petición,
    /// respuesta de estado 200, detalle extendido, comentario del detalle, entrada de timeline y
    /// comentario creado 201).</summary>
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
        typeof(TransitionIncidentRequest),
        typeof(AssignIncidentRequest),
        typeof(AddIncidentCommentRequest),
        typeof(IncidentStateResponse),
        typeof(IncidentDetailResponse),
        typeof(IncidentCommentItemResponse),
        typeof(IncidentTimelineEntryResponse),
        typeof(IncidentCommentResponse),
        // Spec 008 (T4): adjuntos — 201 de subida y item del detalle (Enmienda 1: SIN storageKey).
        typeof(UploadAttachmentResponse),
        typeof(AttachmentItemResponse),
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

        // Spec 007 (T4a): los ejemplos del ciclo de vida anclan en la MISMA forma kebab.
        AssertExample(schemas, "TransitionIncidentRequest", "to", expectedExample: "in-progress");
        AssertExample(schemas, "AssignIncidentRequest", "assignee-id", expectedExample: "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
        AssertExample(schemas, "AssignIncidentRequest", "auto", expectedExample: "true");
        AssertExample(schemas, "AddIncidentCommentRequest", "is-internal", expectedExample: "true");
        AssertExample(schemas, "IncidentStateResponse", "status", expectedExample: "InProgress");
        AssertExample(schemas, "IncidentStateResponse", "assigned-at", expectedExample: "2026-12-16T10:05:00Z");
        AssertExample(schemas, "IncidentDetailResponse", "assigned-at", expectedExample: "2026-12-16T10:05:00Z");
        AssertExample(schemas, "IncidentCommentItemResponse", "author-email", expectedExample: "reporter@fixedfy.test");
        AssertExample(schemas, "IncidentTimelineEntryResponse", "actor-email", expectedExample: "agent@fixedfy.test");
        AssertExample(schemas, "IncidentCommentResponse", "is-internal", expectedExample: "true");

        // Spec 008 (T4): los ejemplos de adjuntos anclan en la MISMA forma kebab.
        AssertExample(schemas, "UploadAttachmentResponse", "file-name", expectedExample: "informe-junio.pdf");
        AssertExample(schemas, "UploadAttachmentResponse", "content-type", expectedExample: "application/pdf");
        AssertExample(schemas, "UploadAttachmentResponse", "size-bytes", expectedExample: "2048");
        AssertExample(schemas, "UploadAttachmentResponse", "created-at", expectedExample: "2026-12-16T10:07:00Z");
        AssertExample(schemas, "AttachmentItemResponse", "uploaded-by-email", expectedExample: "reporter@fixedfy.test");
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

    /// <summary>
    /// Spec 007 (T4a, §5): los 3 POST sub-recurso de <c>/incidents/{id}</c> declaran el patrón
    /// del filtro: <c>createIncidentComment</c> (201 + Location …/comments/{commentId} + 401) y
    /// <c>transitionIncident</c>/<c>assignIncident</c> (200, sin Location, con 401).
    /// </summary>
    [Fact]
    public async Task LifecycleMutations_DeclareLocationHeaderAndUnauthorized()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        var commented = paths.GetProperty("/api/v1/incidents/{id}/comments").GetProperty("post");
        AssertLocationHeader(commented, "/api/v1/incidents/{id}/comments/{commentId}");
        AssertUnauthorized(commented);

        AssertUnauthorized(paths.GetProperty("/api/v1/incidents/{id}/transition").GetProperty("post"));
        AssertUnauthorized(paths.GetProperty("/api/v1/incidents/{id}/assign").GetProperty("post"));

        // Los 200 de transition/assign NO declaran Location (no se crea recurso).
        foreach (var mutated in new[]
                 {
                     paths.GetProperty("/api/v1/incidents/{id}/transition").GetProperty("post"),
                     paths.GetProperty("/api/v1/incidents/{id}/assign").GetProperty("post"),
                 })
        {
            Assert.False(
                mutated.GetProperty("responses").GetProperty("200")
                    .TryGetProperty("headers", out var headers) && headers.TryGetProperty("Location", out _),
                "transition/assign no crean recurso: el 200 no debe declarar Location.");
        }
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
                     // Spec 007 (T4a): ciclo de vida, MISMO estilo camel (barra anti-Pascal).
                     "transitionIncident", "assignIncident", "createIncidentComment",
                     // Spec 008 (T4): adjuntos, MISMO estilo camel.
                     "createIncidentAttachment", "downloadAttachment",
                 })
        {
            Assert.Contains(expected, operationIds);
        }
    }

    /// <summary>
    /// Spec 006 T8 (deuda H-05a de 005): los operationIds de los contratos 002–004 en el doc vivo
    /// deben seguir el MISMO estilo camel que el fixture determinista (fuente de la generación del
    /// api-client web/móvil), sin regresión Pascal. Los nombres EXACTOS son los del fixture
    /// <c>frontend-web/fixtures/swagger.sample.json</c>.
    /// </summary>
    [Fact]
    public async Task IdentityOperations_ExposeCamelOperationIds()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        var operationIds = paths.EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject(), (_, operation) => operation.Value.GetProperty("operationId").GetString())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var expected in new[]
                 {
                     "getRoot",
                     "authLogin", "authTwoFactorVerify", "authRefresh", "authLogout",
                     "provisionOrganization",
                     "listUsers", "inviteUser", "manageUser",
                     "changeOwnPassword", "exportOwnData", "deleteOwnAccount",
                     "twoFactorSetup", "twoFactorActivate",
                     "twoFactorRegenerateRecoveryCodes", "twoFactorDisable",
                 })
        {
            Assert.Contains(expected, operationIds);
        }
    }

    /// <summary>Barrera global contra la regresión Pascal (H-05a): NINGÚN operationId del doc vivo
    /// puede empezar por mayúscula; todo el contrato es camel (estilo del fixture y del api-client).</summary>
    [Fact]
    public async Task SwaggerJson_AllOperationIdsAreCamel()
    {
        using var document = await GetSwaggerDocumentAsync();

        var pascal = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject(), (_, operation) => operation.Value.GetProperty("operationId").GetString()!)
            .Where(operationId => operationId.Length > 0 && char.IsUpper(operationId[0]))
            .ToList();

        Assert.True(pascal.Count == 0, $"OperationIds en Pascal (regresión H-05a): {string.Join(", ", pascal)}.");
    }

    /// <summary>
    /// Spec 006 T8 (deuda H-05b de 005): las mutaciones de /users de 003 declaran el MISMO patrón
    /// declarativo que taxonomía: <c>inviteUser</c> (201 + Location <c>/api/v1/users/&#123;id&#125;</c> + 401)
    /// y <c>manageUser</c> (401). El provisioning de organizaciones NO lo declara: es anónimo
    /// (401 no aplica) y su 201 no lleva Location (H10 de 003).
    /// </summary>
    [Fact]
    public async Task IdentityMutations_DeclareLocationHeaderAndUnauthorized()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        var invited = paths.GetProperty("/api/v1/users").GetProperty("post");
        AssertLocationHeader(invited, "/api/v1/users/{id}");
        AssertUnauthorized(invited);

        AssertUnauthorized(paths.GetProperty("/api/v1/users/{id}").GetProperty("patch"));
    }

    /// <summary>
    /// Spec 008 (T4, §5 + Enmienda 1): los 2 endpoints de adjuntos declaran el patrón del filtro
    /// declarativo (lo que <c>.Produces</c> de minimal APIs no puede expresar):
    /// <c>createIncidentAttachment</c> — requestBody multipart/form-data REQUERIDO con EXACTAMENTE
    /// el part <c>file</c> binario (D8), 201 + Location <c>…/attachments/{attachmentId}</c> (el
    /// cliente SOLO conoce el attachmentId) + 401; y <c>downloadAttachment</c> — 200 BINARIO
    /// <c>application/octet-stream</c> con las cabeceras seguras D5 (nosniff / CSP sandbox /
    /// Content-Disposition) + 401.
    /// </summary>
    [Fact]
    public async Task AttachmentOperations_DeclareMultipartLocationUnauthorizedAndBinaryDownload()
    {
        using var document = await GetSwaggerDocumentAsync();
        var paths = document.RootElement.GetProperty("paths");

        var uploaded = paths.GetProperty("/api/v1/incidents/{id}/attachments").GetProperty("post");
        Assert.Equal("createIncidentAttachment", uploaded.GetProperty("operationId").GetString());

        // requestBody multipart/form-data REQUERIDO: UN part "file" de tipo binario (D8).
        var requestBody = uploaded.GetProperty("requestBody");
        Assert.True(requestBody.GetProperty("required").GetBoolean(), "El requestBody multipart no es requerido.");
        var multipartSchema = requestBody.GetProperty("content")
            .GetProperty("multipart/form-data").GetProperty("schema");
        Assert.Equal("object", multipartSchema.GetProperty("type").GetString());
        var filePart = multipartSchema.GetProperty("properties").GetProperty("file");
        Assert.Equal("string", filePart.GetProperty("type").GetString());
        Assert.Equal("binary", filePart.GetProperty("format").GetString());
        Assert.Contains(
            "file",
            multipartSchema.GetProperty("required").EnumerateArray().Select(required => required.GetString()),
            StringComparer.Ordinal);

        AssertLocationHeader(uploaded, "/api/v1/incidents/{id}/attachments/{attachmentId}");
        AssertUnauthorized(uploaded);

        var downloaded = paths.GetProperty("/api/v1/incidents/{id}/attachments/{attachmentId}").GetProperty("get");
        Assert.Equal("downloadAttachment", downloaded.GetProperty("operationId").GetString());

        // 200 BINARIO (application/octet-stream, schema string/binary) con las cabeceras D5.
        var ok = downloaded.GetProperty("responses").GetProperty("200");
        var binary = ok.GetProperty("content").GetProperty("application/octet-stream");
        Assert.Equal("string", binary.GetProperty("schema").GetProperty("type").GetString());
        Assert.Equal("binary", binary.GetProperty("schema").GetProperty("format").GetString());
        foreach (var headerName in new[] { "X-Content-Type-Options", "Content-Security-Policy", "Content-Disposition" })
        {
            Assert.True(
                ok.GetProperty("headers").TryGetProperty(headerName, out _),
                $"El 200 de la descarga no declara la cabecera D5 '{headerName}'.");
        }

        AssertUnauthorized(downloaded);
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
            "El 201 de la mutación no declara la cabecera 'Location'.");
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
            "La mutación no declara el 401.");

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
