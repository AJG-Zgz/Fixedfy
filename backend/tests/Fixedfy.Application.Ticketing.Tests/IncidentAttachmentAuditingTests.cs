using Fixedfy.Application.Ticketing.Behaviors;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Auditoría de la subida de adjuntos (spec 008, §10/D9): acción <c>IncidentAttachmentAdded</c>
/// con diff <c>{attachmentId, fileName (SANEADO), sizeBytes}</c> — JAMÁS el contenido del
/// fichero — y variante forense <c>IncidentAttachmentFailed</c> (intentos SIN el nombre: es
/// contenido hostil no saneado; DECISIÓN T2). Las descargas no se auditan (lecturas, §10).
/// </summary>
public class IncidentAttachmentAuditingTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid IncidentId = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly RecordingIncidentAuditLogger _audit = new();

    private IncidentAuditingBehavior<TRequest, TResponse> Behavior<TRequest, TResponse>()
        where TRequest : notnull =>
        new(_audit, _tenant, _clock);

    [Fact]
    public async Task Handle_UploadSucceeded_WritesAddedAuditWithSanitizedMetadata()
    {
        var command = new UploadIncidentAttachmentCommand(
            Actor, IncidentId, "application/pdf", "informe.pdf", Stream.Null);
        var attachment = AttachmentForTest();

        await Behavior<UploadIncidentAttachmentCommand, Result<Attachment>>()
            .Handle(command, () => Task.FromResult(Result.Success(attachment)), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentAttachmentAdded");
        entry.Entity.Should().Be("Incident");
        entry.EntityId.Should().Be(IncidentId.ToString()); // el timeline D4 es por INCIDENTE
        entry.TenantId.Should().Be(TestTenants.TenantA);
        entry.ActorId.Should().Be(Actor);
        entry.OccurredAt.Should().Be(Now);
        entry.Diff.Should().Contain($"\"attachmentId\":\"{attachment.Id.Value}\"");
        entry.Diff.Should().Contain("\"fileName\":\"informe-saneado.pdf\"");
        entry.Diff.Should().Contain($"\"sizeBytes\":{attachment.SizeBytes}");
        entry.Diff.Should().NotContain("MZ"); // JAMÁS el contenido del fichero (§10)
    }

    [Fact]
    public async Task Handle_UploadFailed_WritesFailedAuditWithoutFileName()
    {
        var command = new UploadIncidentAttachmentCommand(
            Actor, IncidentId, "application/pdf", "../traversal-maligno.pdf", Stream.Null);
        var response = Result.Failure<Attachment>(new Error("Attachment.InvalidType", "no coincide"));

        await Behavior<UploadIncidentAttachmentCommand, Result<Attachment>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentAttachmentFailed");
        entry.EntityId.Should().BeNull(); // nada se aplicó (patrón forense de 006)
        entry.Diff.Should().Contain("Attachment.InvalidType");        // failureReason
        entry.Diff.Should().Contain("\"contentType\":\"application/pdf\""); // declarado (allowlist)
        entry.Diff.Should().NotContain("traversal-maligno"); // el nombre hostil NO se persiste
        entry.Diff.Should().NotContain("\"fileName\"");      // ni ningún nombre del intento
    }

    [Fact]
    public async Task Handle_DownloadQuery_WritesNoAudit()
    {
        // Lectura (§10/consistencia 005/007): la descarga NO se audita en el pipeline.
        var query = new Queries.DownloadAttachmentQuery(Actor, IncidentId, Guid.NewGuid());
        var response = Result<Ports.AttachmentDownload>.Success(
            new Ports.AttachmentDownload(
                Guid.NewGuid(), IncidentId, "a.pdf", "application/pdf", 10, "abc"));

        await Behavior<Queries.DownloadAttachmentQuery, Result<Ports.AttachmentDownload>>()
            .Handle(query, () => Task.FromResult(response), default);

        _audit.Entries.Should().BeEmpty();
    }

    private static Attachment AttachmentForTest()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        var attached = incident.AddAttachment(
            Guid.NewGuid().ToString("N"), "informe-saneado.pdf", "application/pdf", 2048,
            ActorId.From(Actor), new FixedClock(Now));

        if (attached.IsFailure)
        {
            throw new InvalidOperationException("Test factory: invalid attachment");
        }

        return attached.Value;
    }
}
