using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// Integración de ADJUNTOS sobre el host REAL (spec 008, US-1…US-3, T4): subida multipart
/// validada (201 + Location + cuerpo exacto SIN storageKey + auditoría
/// <c>IncidentAttachmentAdded</c> sin contenido), capado del transporte (413 temprano por
/// Content-Length y 413 por cap de sección), magic bytes fail-closed (415), fichero vacío (422),
/// guard D2 en Closed (409), cuota real denegante (403), forma multipart (400) y gates 401;
/// descarga autorizada con cabeceras seguras de D5 y roundtrip REAL por LocalFileStorage,
/// aislamiento (cross-tenant ≡ inexistente ≡ ajeno a la incidencia → 404 uniforme), filename
/// saneado (<c>../</c>) y RFC 5987; listado DESC en el detalle y ESCANEO anti-fuga de la clave
/// de storage en todas las respuestas JSON. Dual-BD en <see cref="AttachmentDualDatabaseTests"/>.
/// </summary>
public sealed class AttachmentEndpointsTests
{
    // ------------------------------------------------------------------ US-1: subida

    /// <summary>US-1: subida válida de un pdf → 201 con Location EXACTA
    /// <c>/api/v1/incidents/{id}/attachments/{attachmentId}</c>, cuerpo con la forma EXACTA del
    /// contrato (8 propiedades kebab, SIN clave de storage) y auditoría
    /// <c>IncidentAttachmentAdded</c> con diff <c>{attachmentId, fileName, sizeBytes}</c> JAMÁS
    /// con el contenido del fichero.</summary>
    [Fact]
    public async Task Upload_ValidPdf_Returns201WithExactBodyLocationAndAuditWithoutContent()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Con adjunto", "Descripción.", categoryId, priorityId);

        const int fileSize = 2_048;
        var content = PdfBytes(fileSize, "MARCADOR-CONTENIDO-UNICO");
        using var response = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", content);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var responseBody = await response.Content.ReadAsStringAsync();
        var body = JsonDocument.Parse(responseBody).RootElement;
        var attachmentId = body.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, attachmentId);
        Assert.Equal(
            $"/api/v1/incidents/{incidentId}/attachments/{attachmentId}",
            response.Headers.Location!.ToString());

        // Forma EXACTA del contrato 201 (kebab): 8 propiedades, ninguna clave de storage.
        Assert.Equal(
            new[] { "content-type", "created-at", "file-name", "id", "incident-id", "size-bytes", "uploaded-by", "uploaded-by-email" }
                .OrderBy(name => name, StringComparer.Ordinal),
            body.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(incidentId, body.GetProperty("incident-id").GetGuid());
        Assert.Equal("informe.pdf", body.GetProperty("file-name").GetString());
        Assert.Equal("application/pdf", body.GetProperty("content-type").GetString());
        Assert.Equal(fileSize, body.GetProperty("size-bytes").GetInt64());
        Assert.Equal(TaxonomyTestSupport.AdminEmail, body.GetProperty("uploaded-by-email").GetString());
        Assert.NotEqual(Guid.Empty, body.GetProperty("uploaded-by").GetGuid());
        Assert.DoesNotContain("storageKey", responseBody, StringComparison.Ordinal);
        Assert.DoesNotContain("storage-key", responseBody, StringComparison.Ordinal);

        // Auditoría §10: diff {attachmentId, fileName, sizeBytes} — JAMÁS el contenido.
        var audit = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
        Assert.Equal(TaxonomyTestSupport.TenantA, audit.TenantId);
        Assert.Equal(incidentId.ToString(), audit.EntityId);
        Assert.Contains("\"attachmentId\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"fileName\":\"informe.pdf\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains($"\"sizeBytes\":{fileSize}", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("MARCADOR-CONTENIDO-UNICO", audit.Diff, StringComparison.Ordinal);

        // US-3 (regresión inmediata): visible en el detalle con el MISMO id.
        using var detail = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}"), adminToken));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var attachments = JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("attachments");
        Assert.Single(attachments.EnumerateArray(), item => item.GetProperty("id").GetGuid() == attachmentId);
    }

    /// <summary>US-1 (forma del contrato multipart): un form multipart BIEN FORMADO sin un part
    /// <c>file</c> único → 400 <c>ValidationFailed</c> con el campo <c>file</c> en
    /// <c>errors</c> (misma forma que el pipeline FluentValidation), sin efectos.</summary>
    [Fact]
    public async Task Upload_MissingFilePart_Returns400ValidationFailedWithFileError()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Sin fichero", "Descripción.", categoryId, priorityId);

        // Un part de TEXTO (form bien formado) sin ningún part "file": el cuerpo malformado
        // (multipart sin terminador) es OTRA cosa — InvalidDataException → 413 de transporte.
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("solo un campo de texto"), "note");
        using var request = TaxonomyTestSupport.Authenticated(new HttpRequestMessage(
            HttpMethod.Post, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/attachments")
        {
            Content = form,
        }, adminToken);
        using var response = await client.SendAsync(request);
        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(problem.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty("file", out _), "Falta el campo 'file' en errors.");

        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
    }

    /// <summary>US-1/D3 (capado del transporte, temprano): un body con <c>Content-Length</c>
    /// declarada por encima de 10 MB + 64 KB de overhead multipart → 413
    /// <c>Attachment.TooLarge</c> SIN leer el cuerpo (rechazo por cabecera), sin efectos.</summary>
    [Fact]
    public async Task Upload_DeclaredLengthOverTransportCap_Returns413Early()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Demasiado grande", "Descripción.", categoryId, priorityId);

        // 11 MB de contenido declarado: Content-Length total > 10 MB + 64 KB → 413 temprano.
        var oversized = PdfBytes(11_000_000);
        using var response = await UploadAsync(client, adminToken, incidentId, "enorme.pdf", "application/pdf", oversized);
        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal("AttachmentTooLarge", code);
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));

        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
    }

    /// <summary>US-1/D3 (cap por sección): un fichero de EXACTAMENTE 10 MB + 1 byte pasa el
    /// capado temprano (su Content-Length total entra dentro del margen) pero rebosa el cap de
    /// buffer por sección (<c>FormOptions.MultipartBodyLengthLimit</c> = 10 MB) → 413 con el
    /// MISMO código <c>Attachment.TooLarge</c>.</summary>
    [Fact]
    public async Task Upload_FileExactlyOverSectionCap_Returns413TooLarge()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Un byte de más", "Descripción.", categoryId, priorityId);

        var justOver = PdfBytes(10_485_760 + 1); // Attachment.MaxSizeBytes + 1
        using var response = await UploadAsync(client, adminToken, incidentId, "justo.pdf", "application/pdf", justOver);
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal("AttachmentTooLarge", code);
        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
    }

    /// <summary>US-1/D3 (magic bytes fail-closed): un ejecutable (<c>MZ…</c>) con MIME
    /// mentiroso <c>application/pdf</c> → 415 <c>Attachment.InvalidType</c>; NADA persistido
    /// (ni storage ni hijas) e intento forense <c>IncidentAttachmentFailed</c> sin el nombre.</summary>
    [Fact]
    public async Task Upload_ExeDisguisedAsPdf_Returns415InvalidTypeAndNothingPersisted()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "MIME mentiroso", "Descripción.", categoryId, priorityId);

        using var response = await UploadAsync(client, adminToken, incidentId, "malware.pdf", "application/pdf", ExeBytes(1_024));
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
        Assert.Equal("AttachmentInvalidType", code);

        // Sin efectos: sin adjunto en el detalle, sin auditoría de éxito; el intento forense
        // registra la razón SIN el nombre hostil (decisión T2).
        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
        var forensic = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentFailed"));
        Assert.Contains("\"failureReason\":\"Attachment.InvalidType\"", forensic.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("malware", forensic.Diff, StringComparison.Ordinal);
        Assert.Equal(0, (await ReadDetailAsync(client, adminToken, incidentId))
            .GetProperty("attachments").GetArrayLength());
    }

    /// <summary>US-1/D3: fichero VACÍO (0 bytes) → 422 <c>Attachment.InvalidSize</c> (el
    /// invariante del agregado exige SizeBytes &gt; 0), sin efectos.</summary>
    [Fact]
    public async Task Upload_EmptyFile_Returns422InvalidSize()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Fichero vacío", "Descripción.", categoryId, priorityId);

        using var response = await UploadAsync(client, adminToken, incidentId, "vacio.pdf", "application/pdf", []);
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("AttachmentInvalidSize", code);
        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
    }

    /// <summary>US-1/D2: subir a una incidencia en <c>Closed</c> → 409
    /// <c>InvalidTransition</c> (el MISMO código de la máquina 007: historial congelado),
    /// antes de cuota/413/415 y sin efectos.</summary>
    [Fact]
    public async Task Upload_OnClosedIncident_Returns409InvalidTransition()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Cerrada con intento", "Descripción.", categoryId, priorityId);

        // Open → InProgress → Resolved → Closed (el TenantAdmin porta Incident:Transition).
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, adminToken, incidentId, "in-progress")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, adminToken, incidentId, "resolved")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, adminToken, incidentId, "closed")).StatusCode);

        using var response = await UploadAsync(client, adminToken, incidentId, "tardio.pdf", "application/pdf", PdfBytes(1_024));
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("InvalidTransition", code);
        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
        Assert.Equal(0, (await ReadDetailAsync(client, adminToken, incidentId))
            .GetProperty("attachments").GetArrayLength());
    }

    /// <summary>US-1/D6 (cuota): el guard REAL deniega (<c>Billing:Enabled=true</c> + Mock +
    /// <c>MaxAttachmentBytes=1024</c> — AGENTS §6) → 403 <c>QuotaExceeded</c> sin persistir
    /// nada (ni hijas ni fichero en el storage local).</summary>
    [Fact]
    public async Task Upload_QuotaExhaustedByRealGuard_Returns403QuotaExceededWithoutSideEffects()
    {
        var billing = new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
            ["Billing:Provider"] = "Mock",
            ["Billing:Mock:MaxAttachmentBytes"] = "1024",
        };
        using var factory = TaxonomyTestSupport.CreateFactory(billing);
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Cuota de storage", "Descripción.", categoryId, priorityId);

        using var response = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(2_048));
        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("QuotaExceeded", code);
        Assert.True(problem.TryGetProperty("trace-id", out _));

        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded"));
        Assert.Equal(0, (await ReadDetailAsync(client, adminToken, incidentId))
            .GetProperty("attachments").GetArrayLength());
    }

    // ------------------------------------------------------------------ BE-DO-01 (017): rate limit de subida

    /// <summary>BE-DO-01 (spec 017): con <c>AttachmentRateLimit:MaxUploadsPerMinute=2</c>, la 3ª
    /// subida del MISMO actor en la ventana → 429 con cabecera <c>Retry-After</c> y ProblemDetails
    /// <c>RateLimitExceeded</c> (el MISMO contrato 429 de Identity reutilizado — sin código nuevo),
    /// sin efectos (solo 2 adjuntos auditados) y SIN consumir el limiter de otro actor
    /// (partición por <c>sub</c>: el Agent sigue subiendo con normalidad).</summary>
    /// <remarks>
    /// <b>Aislamiento del estado del limiter</b>: <c>IRateLimiter</c> (
    /// <c>MemoryRateLimiter</c>) es singleton en DI, pero CADA test crea su PROPIO factory (
    /// <c>TaxonomyTestSupport.CreateFactory</c> → host nuevo por test, BD SQLite temporal única),
    /// de modo que la partición <c>ratelimit:attachments:upload:{sub}</c> nace vacía para este
    /// test y muere con él: ni los demás tests de subida de este fichero (limiter por defecto
    /// 10/min en SUS hosts) ni otros tests de 429 de Identity comparten estado con esta prueba.
    /// Los helpers de preparación (login, taxonomía, creación de incidencia) no tocan esta
    /// partición: solo <c>POST /{id}/attachments</c> la consume.
    /// </remarks>
    [Fact]
    public async Task Upload_ExceedingActorRateLimit_Returns429WithRetryAfterAndProblemDetails()
    {
        var limits = new Dictionary<string, string?>
        {
            ["AttachmentRateLimit:MaxUploadsPerMinute"] = "2",
        };
        using var factory = TaxonomyTestSupport.CreateFactory(limits);
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Rate limit de subida", "Descripción.", categoryId, priorityId);

        // 1ª y 2ª subida del admin: dentro del límite → 201.
        using var first = await UploadAsync(client, adminToken, incidentId, "uno.pdf", "application/pdf", PdfBytes(1_024));
        using var second = await UploadAsync(client, adminToken, incidentId, "dos.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        // 3ª del MISMO actor: agotada la partición → 429 con Retry-After y ProblemDetails.
        using var third = await UploadAsync(client, adminToken, incidentId, "tres.pdf", "application/pdf", PdfBytes(1_024));
        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(third);

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("RateLimitExceeded", code);
        Assert.True(problem.TryGetProperty("detail", out var detail));
        Assert.False(string.IsNullOrWhiteSpace(detail.GetString()));

        // Cabecera Retry-After: segundos restantes de la ventana de 1 minuto (1..60).
        var retryAfter = Assert.Single(third.Headers.GetValues("Retry-After"));
        Assert.True(int.TryParse(retryAfter, out var seconds));
        Assert.InRange(seconds, 1, 60);

        // Sin efectos de la 3ª: exactamente los 2 adjuntos legítimos, sin auditoría extra.
        var uploads = await TaxonomyTestSupport.ReadAuditEntriesAsync(factory, "IncidentAttachmentAdded");
        Assert.Equal(2, uploads.Count);
        Assert.Equal(2, (await ReadDetailAsync(client, adminToken, incidentId))
            .GetProperty("attachments").GetArrayLength());

        // Partición POR ACTOR: otro actor (Agent invitado) no hereda el conteo del admin → 201.
        var agentToken = await InviteAgentAsync(factory, client, adminToken);
        var agentIncidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Partición por actor", "Descripción.", categoryId, priorityId);
        using var agentUpload = await UploadAsync(client, agentToken, agentIncidentId, "del-agente.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, agentUpload.StatusCode);
    }

    /// <summary>Gates: sin token, la subida y la descarga responden 401 (challenge de 002).</summary>
    [Fact]
    public async Task UploadAndDownload_WithoutToken_Return401()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var incidentId = Guid.NewGuid();

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(PdfBytes(1_024)), "file", "informe.pdf");
        using var upload = await client.SendAsync(new HttpRequestMessage(
            HttpMethod.Post, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/attachments")
        {
            Content = form,
        });
        using var download = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get,
            $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/attachments/{Guid.NewGuid()}"));

        Assert.Equal(HttpStatusCode.Unauthorized, upload.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, download.StatusCode);
    }

    // ------------------------------------------------------------------ US-2: descarga

    /// <summary>US-2/D5 (roundtrip REAL por LocalFileStorage): el pdf subido se descarga con el
    /// MISMO contenido byte a byte, el Content-type CANÓNICO y las cabeceras seguras EXACTAS:
    /// <c>Content-Disposition: attachment; filename="informe.pdf"; filename*=UTF-8''informe.pdf</c>,
    /// <c>X-Content-Type-Options: nosniff</c> y <c>Content-Security-Policy: sandbox</c>.</summary>
    [Fact]
    public async Task Download_Pdf_Returns200WithExactSecureHeadersAndIdenticalBytes()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Descarga pdf", "Descripción.", categoryId, priorityId);

        var uploaded = PdfBytes(4_096);
        using var created = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", uploaded);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var response = await DownloadAsync(client, adminToken, incidentId, attachmentId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "attachment; filename=\"informe.pdf\"; filename*=UTF-8''informe.pdf",
            Assert.Single(response.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal(uploaded, await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>US-2/D5 (inline SOLO imágenes seguras): un png se sirve <c>inline</c> con las
    /// MISMAS cabeceras de seguridad y el contenido idéntico.</summary>
    [Fact]
    public async Task Download_Png_IsInlineWithSameSecureHeadersAndIdenticalBytes()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Descarga imagen", "Descripción.", categoryId, priorityId);

        var uploaded = PngBytes(512);
        using var created = await UploadAsync(client, adminToken, incidentId, "captura.png", "image/png", uploaded);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var response = await DownloadAsync(client, adminToken, incidentId, attachmentId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "inline; filename=\"captura.png\"; filename*=UTF-8''captura.png",
            Assert.Single(response.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal(uploaded, await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>US-2 (uniforme, sin oráculo): attachmentId inexistente y de OTRO tenant → el
    /// MISMO 404 <c>IncidentNotFound</c> (mismo código y mismo detail), sin filtrar el id ajeno.</summary>
    [Fact]
    public async Task Download_UnknownAndCrossTenantId_ReturnUniform404()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Ajeno a otros", "Descripción.", categoryId, priorityId);

        using var created = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-t4-adjuntos");
        using var crossTenant = await DownloadAsync(client, adminBToken, incidentId, attachmentId);
        using var unknown = await DownloadAsync(client, adminToken, incidentId, Guid.NewGuid());

        var (crossStatus, crossCode, crossProblem) = await TaxonomyTestSupport.ReadProblemAsync(crossTenant);
        var (unknownStatus, unknownCode, unknownProblem) = await TaxonomyTestSupport.ReadProblemAsync(unknown);

        Assert.Equal(HttpStatusCode.NotFound, crossStatus);
        Assert.Equal(HttpStatusCode.NotFound, unknownStatus);
        Assert.Equal("IncidentNotFound", unknownCode);
        Assert.Equal(unknownCode, crossCode);
        Assert.Equal(unknownProblem.GetProperty("detail").GetString(), crossProblem.GetProperty("detail").GetString());
        Assert.DoesNotContain(attachmentId.ToString(), await crossTenant.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>US-2/Enmienda 1 (pertenencia a la raíz): el attachmentId de OTRA incidencia del
    /// MISMO tenant NO se resuelve desde la incidencia que no lo posee → el MISMO 404 uniforme
    /// (la hija solo es alcanzable desde su incidente propietario).</summary>
    [Fact]
    public async Task Download_AttachmentOfAnotherIncidentSameTenant_Returns404()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var ownerIncidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Propietaria", "Descripción.", categoryId, priorityId);
        var otherIncidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Otra incidencia", "Descripción.", categoryId, priorityId);

        using var created = await UploadAsync(client, adminToken, ownerIncidentId, "informe.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var response = await DownloadAsync(client, adminToken, otherIncidentId, attachmentId);
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("IncidentNotFound", code);
    }

    /// <summary>US-2/D8 (filename traversal): el nombre <c>../evil.pdf</c> se SANEÓ en la subida
    /// (<c>.-evil.pdf</c>, persistido) y la descarga construye la Content-Disposition EXACTA con
    /// el saneado — jamás el original del part.</summary>
    [Fact]
    public async Task Download_TraversalFileName_ServesSanitizedDisposition()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Traversal en nombre", "Descripción.", categoryId, priorityId);

        using var created = await UploadAsync(client, adminToken, incidentId, "../evil.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(".-evil.pdf", body.GetProperty("file-name").GetString());
        var attachmentId = body.GetProperty("id").GetGuid();

        using var response = await DownloadAsync(client, adminToken, incidentId, attachmentId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "attachment; filename=\".-evil.pdf\"; filename*=UTF-8''.-evil.pdf",
            Assert.Single(response.Content.Headers.GetValues("Content-Disposition")));
    }

    /// <summary>US-2 (RFC 5987): el nombre con espacios viaja plano en <c>filename</c> y
    /// percent-encoded en <c>filename*=UTF-8''</c> (el espacio NO pertenece al atributo
    /// seguro del RFC 5987).</summary>
    [Fact]
    public async Task Download_SpaceInFileName_UsesRfc5987Encoding()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Nombre con espacios", "Descripción.", categoryId, priorityId);

        using var created = await UploadAsync(client, adminToken, incidentId, "my file.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var response = await DownloadAsync(client, adminToken, incidentId, attachmentId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "attachment; filename=\"my file.pdf\"; filename*=UTF-8''my%20file.pdf",
            Assert.Single(response.Content.Headers.GetValues("Content-Disposition")));
    }

    /// <summary>US-2/D5 (unidad del constructor de cabeceras, internal visible a tests): nombres
    /// no-ASCII y con comillas — el parámetro plano se compone en ASCII seguro (no-ASCII y
    /// <c>"</c>/<c>\</c> → <c>_</c>) y el nombre REAL viaja en <c>filename*=UTF-8''</c> con
    /// codificación RFC 5987 exacta.</summary>
    [Fact]
    public void BuildContentDisposition_NonAsciiAndQuotes_ComposeAsciiFallbackPlusRfc5987()
    {
        Assert.Equal(
            "attachment; filename=\"informe a_o.pdf\"; filename*=UTF-8''informe%20a%C3%B1o.pdf",
            AttachmentEndpoints.BuildContentDisposition(inline: false, "informe año.pdf"));
        Assert.Equal(
            "inline; filename=\"a_b.pdf\"; filename*=UTF-8''a%22b.pdf",
            AttachmentEndpoints.BuildContentDisposition(inline: true, "a\"b.pdf"));
        Assert.Equal(
            "attachment; filename=\"informe.pdf\"; filename*=UTF-8''informe.pdf",
            AttachmentEndpoints.BuildContentDisposition(inline: false, "informe.pdf"));
    }

    /// <summary>US-2 (carrera de storage): si el objeto desaparece del storage tras el lookup de
    /// metadatos (borrado directo del directorio raíz local), la descarga responde el MISMO 404
    /// uniforme sin filtrar el fallo interno.</summary>
    [Fact]
    public async Task Download_MissingStorageObject_ReturnsUniform404()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Objeto ausente", "Descripción.", categoryId, priorityId);

        using var created = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var attachmentId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        // Borrado directo del directorio de storage (simula la carrera tras el lookup).
        foreach (var file in Directory.EnumerateFiles(factory.StorageRoot, "*", SearchOption.AllDirectories))
        {
            File.Delete(file);
        }

        using var response = await DownloadAsync(client, adminToken, incidentId, attachmentId);
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("IncidentNotFound", code);
    }

    // ------------------------------------------------------------------ US-3: listado en el detalle

    /// <summary>US-3: el detalle proyecta <c>attachments</c> en DESC por creación (invariante de
    /// orden), con email del uploader por join, la forma EXACTA de metadatos (7 propiedades kebab,
    /// SIN incident-id y SIN clave de storage) y los datos correctos por id.</summary>
    [Fact]
    public async Task Detail_AttachmentsProjectedDescWithUploaderEmailAndExactShape()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var agentToken = await InviteAgentAsync(factory, client, adminToken);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Listado de adjuntos", "Descripción.", categoryId, priorityId);

        var firstId = await UploadAndGetIdAsync(client, adminToken, incidentId, "primero.txt", "text/plain", TextBytes(512));
        var secondId = await UploadAndGetIdAsync(client, adminToken, incidentId, "segundo.pdf", "application/pdf", PdfBytes(2_048));

        // El AGENTE (otro member con Incident:View) lee el listado: visibilidad real, no del uploader.
        var detail = await ReadDetailAsync(client, agentToken, incidentId);
        var attachments = detail.GetProperty("attachments").EnumerateArray().ToList();

        Assert.Equal(2, attachments.Count);
        Assert.Equal(
            new HashSet<Guid> { firstId, secondId },
            attachments.Select(item => item.GetProperty("id").GetGuid()).ToHashSet());

        // DESC por creación (invariante): el primero del listado no es más antiguo que el segundo.
        Assert.True(
            attachments[0].GetProperty("created-at").GetDateTimeOffset()
                >= attachments[1].GetProperty("created-at").GetDateTimeOffset(),
            "El listado de adjuntos no está en orden DESC por creación.");

        // Forma EXACTA de cada item: 7 propiedades (SIN incident-id: la fija la raíz del detalle).
        foreach (var item in attachments)
        {
            Assert.Equal(
                new[] { "content-type", "created-at", "file-name", "id", "size-bytes", "uploaded-by", "uploaded-by-email" }
                    .OrderBy(name => name, StringComparer.Ordinal),
                item.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
            Assert.Equal(TaxonomyTestSupport.AdminEmail, item.GetProperty("uploaded-by-email").GetString());
        }

        var byId = attachments.ToDictionary(item => item.GetProperty("id").GetGuid());
        Assert.Equal("primero.txt", byId[firstId].GetProperty("file-name").GetString());
        Assert.Equal("text/plain", byId[firstId].GetProperty("content-type").GetString());
        Assert.Equal(512, byId[firstId].GetProperty("size-bytes").GetInt64());
        Assert.Equal("segundo.pdf", byId[secondId].GetProperty("file-name").GetString());
        Assert.Equal("application/pdf", byId[secondId].GetProperty("content-type").GetString());
        Assert.Equal(2_048, byId[secondId].GetProperty("size-bytes").GetInt64());
    }

    /// <summary>Enmienda 1 (escaneo anti-fuga): NINGUNA respuesta JSON del flujo de adjuntos
    /// (201, detalle, lista, ProblemDetails de forma/404/409) contiene la clave de storage en
    /// ninguna de sus formas (storageKey/storage-key); tampoco cabecera alguna de la descarga.</summary>
    [Fact]
    public async Task AttachmentFlow_NeverExposesStorageKeyInAnyResponse()
    {
        using var factory = TaxonomyTestSupport.CreateFactory();
        var adminToken = await TaxonomyTestSupport.LoginAdminAsync(factory);
        var client = factory.CreateClient(TaxonomyTestSupport.CookieLessClient);
        var (categoryId, _, priorityId, _) = await TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Sin fuga de claves", "Descripción.", categoryId, priorityId);

        var bodies = new List<string>();

        using var created = await UploadAsync(client, adminToken, incidentId, "informe.pdf", "application/pdf", PdfBytes(1_024));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        bodies.Add(await created.Content.ReadAsStringAsync());
        var attachmentId = JsonDocument.Parse(bodies[^1]).RootElement.GetProperty("id").GetGuid();

        bodies.Add(await (await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}"), adminToken)))
            .Content.ReadAsStringAsync());
        bodies.Add(await (await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, TaxonomyTestSupport.IncidentsPath), adminToken)))
            .Content.ReadAsStringAsync());

        // ProblemDetails del flujo: 400 de forma (sin part file) y 404 de descarga ajena.
        using var form = new MultipartFormDataContent();
        bodies.Add(await (await client.SendAsync(TaxonomyTestSupport.Authenticated(new HttpRequestMessage(
            HttpMethod.Post, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/attachments")
        {
            Content = form,
        }, adminToken))).Content.ReadAsStringAsync());
        bodies.Add(await (await DownloadAsync(client, adminToken, incidentId, Guid.NewGuid())).Content.ReadAsStringAsync());

        // La descarga legítima: ni su JSON (no hay) ni SUS CABECERAS exponen la clave.
        using var download = await DownloadAsync(client, adminToken, incidentId, attachmentId);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        foreach (var header in download.Headers.Concat(download.Content.Headers))
        {
            Assert.DoesNotContain("storage", header.Key, StringComparison.OrdinalIgnoreCase);
            foreach (var value in header.Value)
            {
                Assert.DoesNotContain("storage", value, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.All(bodies, body =>
        {
            Assert.DoesNotContain("storageKey", body, StringComparison.Ordinal);
            Assert.DoesNotContain("storage-key", body, StringComparison.Ordinal);
        });
    }

    // ------------------------------------------------------------------ helpers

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

    private static Task<HttpResponseMessage> TransitionAsync(
        HttpClient client, string accessToken, Guid incidentId, string to) =>
        client.SendAsync(TaxonomyTestSupport.Authenticated(new HttpRequestMessage(
            HttpMethod.Post, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}/transition")
        {
            Content = new StringContent($$"""{"to":{{TaxonomyTestSupport.Json(to)}}}""", Encoding.UTF8, "application/json"),
        }, accessToken));

    private static async Task<JsonElement> ReadDetailAsync(HttpClient client, string accessToken, Guid incidentId)
    {
        using var detail = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{TaxonomyTestSupport.IncidentsPath}/{incidentId}"), accessToken));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        return JsonDocument.Parse(await detail.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<string> InviteAgentAsync(FixedfyApiFactory factory, HttpClient client, string adminToken)
    {
        var agentEmail = $"agent-adjuntos-{Guid.NewGuid():N}@fixedfy.test";
        return await TaxonomyTestSupport.InviteActivateAndLoginAsync(factory, client, adminToken, agentEmail, "Agent");
    }

    /// <summary>Contenido con firma REAL (magic bytes) + relleno determinista y marcador único
    /// opcional para probar que el diff de auditoría JAMÁS porta el contenido.</summary>
    private static byte[] PdfBytes(int size, string? marker = null) =>
        SignedBytes([(byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-', (byte)'1', (byte)'.', (byte)'4', (byte)'\n'], size, marker);

    private static byte[] PngBytes(int size) =>
        SignedBytes([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], size);

    private static byte[] ExeBytes(int size) => SignedBytes([(byte)'M', (byte)'Z'], size);

    private static byte[] TextBytes(int size) => Encoding.ASCII.GetBytes(new string('x', size));

    private static byte[] SignedBytes(byte[] signature, int size, string? marker = null)
    {
        var filler = Encoding.ASCII.GetBytes(marker ?? string.Empty);
        Assert.True(size >= signature.Length + filler.Length, "El tamaño de prueba no acoge firma+marcador.");

        var bytes = new byte[size];
        signature.CopyTo(bytes, 0);
        filler.CopyTo(bytes, signature.Length);
        for (var offset = signature.Length + filler.Length; offset < size; offset++)
        {
            bytes[offset] = 0x41; // 'A': relleno determinista sin NUL (familia textual segura).
        }

        return bytes;
    }
}
