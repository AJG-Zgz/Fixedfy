using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Files;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-1 (subida de adjuntos, spec 008): hija SOLO vía raíz, orden de guardas determinista
/// (404 → 403 → 409 → cuota → 413/415 → storage → Domain → commit), cuota con el tamaño
/// MEDIDO (D6), filename saneado ANTES del Domain (D8) y evento <c>IncidentAttachmentAdded</c>
/// (D9). El contenido real lo valida el <see cref="FileContentValidator"/> PURO (tests propios).
/// </summary>
public class UploadIncidentAttachmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Reporter = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Outsider = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    private static readonly string Pdf = "application/pdf";
    private static readonly string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    private static readonly byte[] PdfBytes = [.. "%PDF-1.7"u8.ToArray(), .. Enumerable.Repeat((byte)0x20, 100)];

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeTenantPermissionReader _permissions = new();
    private readonly FakeQuotaGuard _quota = new(allowed: true);
    private readonly FileContentValidator _contentValidator = new();
    private readonly FakeFileStorage _storage = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public UploadIncidentAttachmentTests()
    {
        // D1: Reporter puede subir (el adjunto es parte de la conversación); un miembro sin
        // Incident:Comment no.
        _permissions.PermissionsByUser[Reporter] = ["Incident:Comment", "Incident:View"];

        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria.
        _uow = new FakeUnitOfWork(_incidents.SaveChangesAsync);
    }

    private UploadIncidentAttachmentCommandHandler CreateHandler() =>
        new(_incidents, _permissions, _tenant, _quota, _contentValidator, _storage, _uow, _clock, _publisher);

    private static UploadIncidentAttachmentCommand Command(
        Guid actor, Guid incidentId, string contentType, string fileName, byte[] content) =>
        new(actor, incidentId, contentType, fileName, new MemoryStream(content, writable: false));

    [Fact]
    public async Task Handle_ValidPdfByReporter_SucceedsAndAttachesViaRoot()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _storage.SeedKeys(Guid.NewGuid().ToString("N"));

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "informe-de-falla.pdf", PdfBytes), default);

        result.IsSuccess.Should().BeTrue();
        var attachment = result.Value;

        // Hija SOLO vía raíz (AGENTS §2) y metadatos validados.
        incident.Attachments.Should().ContainSingle().Which.Should().Be(attachment);
        attachment.FileName.Value.Should().Be("informe-de-falla.pdf");
        attachment.ContentType.Value.Should().Be(Pdf);
        attachment.SizeBytes.Should().Be(PdfBytes.Length);
        attachment.UploadedBy.Value.Should().Be(Reporter);
        attachment.CreatedAt.Should().Be(Now);
        StorageKey.Create(attachment.StorageKey.Value).IsSuccess.Should().BeTrue();

        // Commit único y evento D9 SIN PII (solo ids + tamaño + actor).
        _uow.CommitCalls.Should().Be(1);
        var domainEvent = _publisher.Published.Should().ContainSingle()
            .Subject.Should().BeOfType<IncidentAttachmentAdded>().Subject;
        domainEvent.IncidentId.Value.Should().Be(incident.Id.Value);
        domainEvent.AttachmentId.Value.Should().Be(attachment.Id.Value);
        domainEvent.SizeBytes.Should().Be(PdfBytes.Length);
        domainEvent.ActorId.Value.Should().Be(Reporter);
    }

    [Fact]
    public async Task Handle_SuccessSavesStorageWithCanonicalTypeAndRewoundStream()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        var key = Guid.NewGuid().ToString("N");
        _storage.SeedKeys(key);

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, "Application/PDF", "informe.pdf", PdfBytes), default);

        result.IsSuccess.Should().BeTrue();
        _storage.Saved.Should().ContainSingle();
        var (content, contentType, positionAtSave) = _storage.Saved[0];
        contentType.Should().Be("application/pdf"); // forma canónica (minúsculas, sin parámetros)
        positionAtSave.Should().Be(0);              // el validador rebobina: copia ÍNTEGRA
        result.Value.StorageKey.Value.Should().Be(key);
    }

    [Fact]
    public async Task Handle_UnknownIncident_ReturnsUniformNotFound()
    {
        // 404 uniforme (inexistente ≡ cross-tenant, sin oráculo): el storage NUNCA se toca.
        var result = await CreateHandler().Handle(
            Command(Reporter, Guid.NewGuid(), Pdf, "informe.pdf", PdfBytes), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
        _storage.Saved.Should().BeEmpty();
        _quota.AllowAddAttachmentCalls.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CrossTenantIncident_ReturnsUniformNotFound()
    {
        var incident = TestIncidents.Create(TestTenants.TenantB, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "informe.pdf", PdfBytes), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
        _storage.Saved.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ActorWithoutCommentPermission_ReturnsForbidden()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(
            Command(Outsider, incident.Id.Value, Pdf, "informe.pdf", PdfBytes), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.UploadForbidden");
        _storage.Saved.Should().BeEmpty();
        incident.Attachments.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ClosedIncident_ReturnsInvalidTransitionBeforeContentValidation()
    {
        // D2/orden de la spec: 409 ANTES de la validación de contenido — el contenido es un exe
        // con MIME de pdf (daría 415 si se llegara a validar): el 409 gana.
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Closed, Now);
        _incidents.SeedCommitted([incident]);
        byte[] exe = [.. "MZ"u8.ToArray(), .. Enumerable.Repeat((byte)0x00, 60)];

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "informe.pdf", exe), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        _quota.AllowAddAttachmentCalls.Should().BeEmpty(); // 409 ANTES de la cuota (D6)
        _storage.Saved.Should().BeEmpty();                 // y ANTES del storage
        incident.Attachments.Should().BeEmpty();
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_QuotaDenied_ThrowsQuotaExceededBeforeContentValidation()
    {
        // D6/orden de la spec: cuota ANTES de 413/415 — contenido inválido (exe con MIME pdf)
        // pero la denegación de cuota gana (canal de excepción existente → 403 QuotaExceeded).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        var deniedQuota = new FakeQuotaGuard(allowed: false);
        var handler = new UploadIncidentAttachmentCommandHandler(
            _incidents, _permissions, _tenant, deniedQuota, _contentValidator, _storage, _uow, _clock, _publisher);
        byte[] exe = [.. "MZ"u8.ToArray(), .. Enumerable.Repeat((byte)0x00, 60)];

        var act = () => handler.Handle(
            Command(Reporter, incident.Id.Value, Pdf, "informe.pdf", exe), default);

        await act.Should().ThrowAsync<QuotaExceededException>();
        deniedQuota.AllowAddAttachmentCalls.Should().ContainSingle()
            .Which.Bytes.Should().Be(exe.Length); // tamaño MEDIDO del stream (D6)
        _storage.Saved.Should().BeEmpty();
        incident.Attachments.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_QuotaReceivesMeasuredStreamLength()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _storage.SeedKeys(Guid.NewGuid().ToString("N"));

        await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "informe.pdf", PdfBytes), default);

        // La cuota se evalúa con el tamaño real del contenido, no con un header del cliente.
        _quota.AllowAddAttachmentCalls.Should().ContainSingle()
            .Which.Should().Be((TestTenants.TenantA, (long)PdfBytes.Length));
    }

    [Fact]
    public async Task Handle_OversizedContent_ReturnsTooLarge()
    {
        // D3: > 10 MB → 413 Attachment.TooLarge (capado en Application, antes del storage).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        var oversized = new FixedLengthStream(Attachment.MaxSizeBytes + 1, PdfBytes);

        var result = await CreateHandler().Handle(
            new UploadIncidentAttachmentCommand(Reporter, incident.Id.Value, Pdf, "enorme.pdf", oversized), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.TooLarge");
        _storage.Saved.Should().BeEmpty();
        incident.Attachments.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_MasqueradedContent_ReturnsInvalidType()
    {
        // D3 fail-closed: exe con MIME de pdf → 415 (magic bytes no confirman el declarado).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        byte[] exe = [.. "MZ"u8.ToArray(), .. Enumerable.Repeat((byte)0x00, 60)];

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "virus.pdf", exe), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.InvalidType");
        _storage.Saved.Should().BeEmpty();
        incident.Attachments.Should().BeEmpty();
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_EmptyContent_ReturnsInvalidSize()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "vacio.pdf", []), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.InvalidSize");
        _storage.Saved.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_TraversalFileNameIsSanitizedBeforeDomain()
    {
        // D8: el nombre se sanea ANTES del Domain y se PERSISTE saneado ('../x.pdf' → '.-x.pdf').
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _storage.SeedKeys(Guid.NewGuid().ToString("N"));

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "../x.pdf", PdfBytes), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.FileName.Value.Should().Be(".-x.pdf"); // sin '..', sin separadores (VO en verde)
        incident.Attachments.Should().ContainSingle().Which.FileName.Value.Should().Be(".-x.pdf");
    }

    [Fact]
    public async Task Handle_BlankFileNameAfterSanitization_PropagatesVoFailure()
    {
        // Defensa en profundidad: el nombre queda vacío tras el saneado → el VO PROPAGA
        // AttachmentFileName.Empty (T4 → 400) ANTES de tocar el storage (sin contenido
        // huérfano); nada se persiste ni se publica.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _storage.SeedKeys(Guid.NewGuid().ToString("N"));

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Pdf, "   ", PdfBytes), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AttachmentFileName.Empty");
        _storage.Saved.Should().BeEmpty();
        incident.Attachments.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ValidDocxAttachesWithCanonicalType()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _storage.SeedKeys(Guid.NewGuid().ToString("N"));
        byte[] docx = [0x50, 0x4B, 0x03, 0x04, .. Enumerable.Repeat((byte)0x00, 40)];

        var result = await CreateHandler().Handle(
            Command(Reporter, incident.Id.Value, Docx.ToUpperInvariant(), "  informe.docx  ", docx), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.ContentType.Value.Should().Be(Docx);
        result.Value.FileName.Value.Should().Be("informe.docx");
    }

    [Fact]
    public async Task Handle_NonSeekableStream_ReturnsInvalidContent()
    {
        // Defensa en profundidad (contrato de transporte): la Api memoriza el multipart — un
        // stream no posicionable es un defecto → 400, sin adivinar el contenido.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        var nonSeekable = new NonSeekableStream(PdfBytes);

        var result = await CreateHandler().Handle(
            new UploadIncidentAttachmentCommand(Reporter, incident.Id.Value, Pdf, "informe.pdf", nonSeekable), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.InvalidContent");
        _storage.Saved.Should().BeEmpty();
    }

    private sealed class FixedLengthStream(long length, byte[] sample) : MemoryStream(sample, writable: false)
    {
        public override long Length => length;
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
    }
}
