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

// Alias del fixture dual-BD compartido (anidado en AuthEndpointsDualDatabaseTests, patrón de 006/007).
using DualDatabase = Fixedfy.Api.Tests.Identity.AuthEndpointsDualDatabaseTests.DualDatabase;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// T4 (specs/008): el MISMO contrato de adjuntos (US-1 subida con auditoría y US-2 descarga con
/// cabeceras seguras D5 + roundtrip real) ejercitado contra PostgreSQL y SQL Server REALES, sin
/// Testcontainers — patrón de <see cref="IncidentLifecycleDualDatabaseTests"/> (misma
/// <c>DualDatabase</c> reutilizada). La MIGRACIÓN <c>AddAttachments</c> se valida de paso: cada
/// prueba crea su base y aplica <c>MigrateAsync</c> al arrancar el host.
/// </summary>
/// <remarks>
/// <para>
/// La matriz de rechazos (413 temprano/cap, 415 magic bytes, 422 vacío, 400 de forma, 409 D2,
/// 403 cuota) y el escaneo anti-fuga viven en <see cref="AttachmentEndpointsTests"/> (SQLite
/// offline); aquí se asegura que la SUBIDA y la DESCARGA legítimas y el AISLAMIENTO D5
/// (cross-tenant ≡ inexistente ≡ ajeno → 404 uniforme) funcionan sobre ambos motores reales.
/// </para>
/// <para>
/// Los tests están marcados <c>[Trait("Requires","docker")]</c>: en local sin Docker no se
/// ejecutan con <c>--filter "Requires!=docker"</c>, solo compilan; las cadenas de conexión
/// llegan por <c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c>/<c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>
/// (service containers de CI o contenedores efímeros locales).
/// </para>
/// </remarks>
public sealed class AttachmentDualDatabaseTests
{
    private const string AdminEmail = "admin@fixedfy.test";
    private const string Password = "Admin123!";
    private const string TemporalPassword = "Temporal9$";
    private const string MemberPassword = "ClaveMiembro9$";

    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    // ------------------------------------------------------------------ US-1: subida

    /// <summary>US-1 (motor REAL + migración AddAttachments): el Agent sube un pdf → 201 con
    /// Location EXACTA, cuerpo con la forma EXACTA del contrato (8 propiedades kebab, SIN clave
    /// de storage) y auditoría <c>IncidentAttachmentAdded</c> con diff
    /// <c>{attachmentId, fileName, sizeBytes}</c> sin contenido; visible en el detalle.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Upload_ValidPdfByAgent_Returns201WithExactBodyAuditAndDetail(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var agentToken = await InviteMemberAsync(client, adminToken, "agent-upload@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Adjunto en Postgres/SqlServer", "Descripción.", categoryId, priorityId);

        const int fileSize = 2_048;
        using var response = await UploadAsync(client, agentToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(fileSize));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var attachmentId = body.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, attachmentId);
        Assert.Equal(
            $"/api/v1/incidents/{incidentId}/attachments/{attachmentId}",
            response.Headers.Location!.ToString());
        Assert.Equal(
            new[] { "content-type", "created-at", "file-name", "id", "incident-id", "size-bytes", "uploaded-by", "uploaded-by-email" }
                .OrderBy(name => name, StringComparer.Ordinal),
            body.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(incidentId, body.GetProperty("incident-id").GetGuid());
        Assert.Equal("informe.pdf", body.GetProperty("file-name").GetString());
        Assert.Equal("application/pdf", body.GetProperty("content-type").GetString());
        Assert.Equal(fileSize, body.GetProperty("size-bytes").GetInt64());
        Assert.Equal("agent-upload@fixedfy.test", body.GetProperty("uploaded-by-email").GetString());

        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("storageKey", responseBody, StringComparison.Ordinal);
        Assert.DoesNotContain("storage-key", responseBody, StringComparison.Ordinal);

        // Auditoría §10: diff {attachmentId, fileName, sizeBytes} del actor REAL, sin contenido.
        var audit = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentAttachmentAdded"));
        Assert.Equal(TenantA, audit.TenantId);
        Assert.Equal(incidentId.ToString(), audit.EntityId);
        Assert.Contains("\"attachmentId\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"fileName\":\"informe.pdf\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains($"\"sizeBytes\":{fileSize}", audit.Diff, StringComparison.Ordinal);

        // US-3 (regresión inmediata sobre el motor real): visible en el detalle.
        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        var attachments = JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("attachments");
        Assert.Single(attachments.EnumerateArray(), item => item.GetProperty("id").GetGuid() == attachmentId);
        Assert.Equal("agent-upload@fixedfy.test", attachments[0].GetProperty("uploaded-by-email").GetString());
    }

    // ------------------------------------------------------------------ US-2: descarga

    /// <summary>US-2/D5 (motor REAL): roundtrip REAL por LocalFileStorage con el pdf subido
    /// descargado byte a byte, Content-type canónico y cabeceras EXACTAS
    /// (<c>attachment</c> + nosniff + CSP sandbox), y el png servido <c>inline</c> con las MISMAS
    /// cabeceras de seguridad.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Download_PdfAndPngRoundtrip_Returns200WithExactHeadersAndIdenticalBytes(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var agentToken = await InviteMemberAsync(client, adminToken, "agent-download@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Descarga en Postgres/SqlServer", "Descripción.", categoryId, priorityId);

        // PDF → attachment; PNG → inline (imágenes seguras de la allowlist D3).
        var pdfId = await UploadAndGetIdAsync(client, agentToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(4_096));
        var pngId = await UploadAndGetIdAsync(client, agentToken, incidentId, "captura.png", "image/png", PngBytes(512));

        using var pdf = await DownloadAsync(client, agentToken, incidentId, pdfId);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "attachment; filename=\"informe.pdf\"; filename*=UTF-8''informe.pdf",
            Assert.Single(pdf.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal("nosniff", Assert.Single(pdf.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("sandbox", Assert.Single(pdf.Headers.GetValues("Content-Security-Policy")));

        using var png = await DownloadAsync(client, agentToken, incidentId, pngId);
        Assert.Equal(HttpStatusCode.OK, png.StatusCode);
        Assert.Equal("image/png", png.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "inline; filename=\"captura.png\"; filename*=UTF-8''captura.png",
            Assert.Single(png.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal("nosniff", Assert.Single(png.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("sandbox", Assert.Single(png.Headers.GetValues("Content-Security-Policy")));

        // Roundtrip real: los bytes servidos son EXACTAMENTE los subidos (LocalFileStorage).
        Assert.Equal(PdfBytes(4_096), await pdf.Content.ReadAsByteArrayAsync());
        Assert.Equal(PngBytes(512), await png.Content.ReadAsByteArrayAsync());
    }

    // ------------------------------------------------------------------ aislamiento D5

    /// <summary>Aislamiento D5 sobre motores REALES (sin oráculo): la descarga con JWT de OTRO
    /// tenant, con attachmentId inexistente y con el attachmentId de OTRA incidencia del MISMO
    /// tenant devuelven el MISMO 404 <c>IncidentNotFound</c> (mismo código y mismo detail), sin
    /// filtrar ids ajenos.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Download_CrossTenantUnknownAndForeignIncident_ReturnUniform404(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Aislado", "Descripción.", categoryId, priorityId);
        var otherIncidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Otra del mismo tenant", "Descripción.", categoryId, priorityId);

        using var created = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var createdElsewhere = await UploadAsync(client, adminToken, otherIncidentId, "otro.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, createdElsewhere.StatusCode);
        var foreignAttachmentId = JsonDocument.Parse(await createdElsewhere.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-t4-adjuntos-dual");
        using var crossTenant = await DownloadAsync(client, adminBToken, incidentId, attachmentId);
        using var unknown = await DownloadAsync(client, adminToken, incidentId, Guid.NewGuid());
        using var foreignIncident = await DownloadAsync(client, adminToken, incidentId, foreignAttachmentId);

        var (crossStatus, crossCode, crossProblem) = await TaxonomyTestSupport.ReadProblemAsync(crossTenant);
        var (unknownStatus, unknownCode, unknownProblem) = await TaxonomyTestSupport.ReadProblemAsync(unknown);
        var (foreignStatus, foreignCode, foreignProblem) = await TaxonomyTestSupport.ReadProblemAsync(foreignIncident);

        Assert.Equal(HttpStatusCode.NotFound, crossStatus);
        Assert.Equal(HttpStatusCode.NotFound, unknownStatus);
        Assert.Equal(HttpStatusCode.NotFound, foreignStatus);
        Assert.Equal("IncidentNotFound", unknownCode);
        Assert.Equal(unknownCode, crossCode);
        Assert.Equal(unknownCode, foreignCode);
        Assert.Equal(unknownProblem.GetProperty("detail").GetString(), crossProblem.GetProperty("detail").GetString());
        Assert.Equal(unknownProblem.GetProperty("detail").GetString(), foreignProblem.GetProperty("detail").GetString());
        Assert.DoesNotContain(attachmentId.ToString(), await crossTenant.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(foreignAttachmentId.ToString(), await foreignIncident.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Guid> SeedAdminAsync(DualDatabase database, string email, Guid tenantId)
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

        return user.Id.Value;
    }

    /// <summary>Invita un miembro POR LA API (admin), lo activa y completa su primer cambio de
    /// contraseña: sesión plena con el rol indicado. Devuelve su access token.</summary>
    private static async Task<string> InviteMemberAsync(
        HttpClient client,
        string adminToken,
        string email,
        string role)
    {
        using var invite = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/users")
            {
                Content = new StringContent(
                    $$"""{"email":{{TaxonomyTestSupport.Json(email)}},"role":{{TaxonomyTestSupport.Json(role)}},"initial-password":{{TaxonomyTestSupport.Json(TemporalPassword)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var memberId = JsonDocument.Parse(await invite.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var activate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{memberId}")
            {
                Content = new StringContent("""{"status":"active"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var (firstToken, _) = await TaxonomyTestSupport.LoginDetailedAsync(client, email, TemporalPassword);
        using var complete = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/me/change-password")
            {
                Content = new StringContent(
                    $$"""{"current-password":{{TaxonomyTestSupport.Json(TemporalPassword)}},"new-password":{{TaxonomyTestSupport.Json(MemberPassword)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, firstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);

        return await LoginForTokenAsync(client, email, MemberPassword);
    }

    private static async Task<string> LoginForTokenAsync(HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = new StringContent(
                $$"""{"email":{{TaxonomyTestSupport.Json(email)}},"password":{{TaxonomyTestSupport.Json(password)}}}""",
                Encoding.UTF8,
                "application/json"),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("access-token").GetString()!;
    }

    /// <summary>Semilla perezosa D3 de la taxonomía del tenant (GET de ambos recursos).</summary>
    private static async Task<(Guid CategoryId, Guid PriorityId)> SeedTaxonomyAsync(HttpClient client, string token)
    {
        using var categories = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories"), token));
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
        var categoryId = JsonDocument.Parse(await categories.Content.ReadAsStringAsync())
            .RootElement[0].GetProperty("id").GetGuid();

        using var priorities = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/priorities"), token));
        Assert.Equal(HttpStatusCode.OK, priorities.StatusCode);
        var priorityId = JsonDocument.Parse(await priorities.Content.ReadAsStringAsync())
            .RootElement[0].GetProperty("id").GetGuid();

        return (categoryId, priorityId);
    }

    private static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client,
        string accessToken,
        Guid incidentId,
        string fileName,
        string contentType,
        byte[] bytes)
    {
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var form = new MultipartFormDataContent();
        form.Add(file, "file", fileName);

        return await client.SendAsync(TaxonomyTestSupport.Authenticated(new HttpRequestMessage(
            HttpMethod.Post, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/attachments")
        {
            Content = form,
        }, accessToken));
    }

    private static async Task<Guid> UploadAndGetIdAsync(
        HttpClient client,
        string accessToken,
        Guid incidentId,
        string fileName,
        string contentType,
        byte[] bytes)
    {
        using var response = await UploadAsync(client, accessToken, incidentId, fileName, contentType, bytes);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> DownloadAsync(
        HttpClient client, string accessToken, Guid incidentId, Guid attachmentId) =>
        client.SendAsync(TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Get,
            $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/attachments/{attachmentId}"), accessToken));

    private static Task<HttpResponseMessage> GetDetailAsync(HttpClient client, string token, Guid incidentId) =>
        client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}"), token));

    /// <summary>Contenido con firma REAL (magic bytes) + relleno determinista sin NUL.</summary>
    private static byte[] PdfBytes(int size) =>
        SignedBytes([(byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-', (byte)'1', (byte)'.', (byte)'4', (byte)'\n'], size);

    private static byte[] PngBytes(int size) =>
        SignedBytes([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], size);

    private static byte[] SignedBytes(byte[] signature, int size)
    {
        Assert.True(size >= signature.Length, "El tamaño de prueba no acoge la firma.");

        var bytes = new byte[size];
        signature.CopyTo(bytes, 0);
        for (var offset = signature.Length; offset < size; offset++)
        {
            bytes[offset] = 0x41; // 'A': relleno determinista sin NUL.
        }

        return bytes;
    }
}
