using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-3 (listado de adjuntos en el detalle, spec 008): <see cref="IncidentDetail.Attachments"/>
/// con metadatos en orden DESC por creación (desempate determinista por Id), email del uploader
/// por join en lectura (D8; huérfano → cadena vacía) y SIN la clave de storage (D4: la descarga
/// usa la ruta propia <c>GET /api/v1/attachments/{key}</c>).
/// </summary>
public class GetIncidentAttachmentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Member = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Uploader1 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Uploader2 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");

    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeIncidentReadEnricher _enricher = new();
    private readonly FakeTenantPermissionReader _permissions = new();
    private readonly FakeIncidentTimelineReader _timeline = new();

    public GetIncidentAttachmentsTests()
    {
        _permissions.PermissionsByUser[Member] = ["Incident:View"];
        _enricher.UserEmails[Uploader1] = "reporter@fixedfy.test";
        // Uploader2 SIN entrada: id huérfano → cadena vacía (nunca datos de otro tenant).
    }

    private GetIncidentQueryHandler CreateHandler() =>
        new(_incidents, _enricher, _permissions, _timeline, _tenant);

    [Fact]
    public async Task Handle_IncidentWithAttachments_ReturnsMetadataDescByEmail()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        TestIncidents.WithAttachment(incident, "primero.pdf", "application/pdf", 1024, Uploader1, Now.AddMinutes(1));
        TestIncidents.WithAttachment(incident, "segundo.docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", 2048, Uploader2, Now.AddMinutes(3));
        TestIncidents.WithAttachment(incident, "tercero.csv", "text/csv", 512, Uploader1, Now.AddMinutes(2));
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(new GetIncidentQuery(Member, incident.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        var attachments = result.Value.Attachments;

        // DESC por creación (los últimos primero); desempate determinista por Id.
        attachments.Should().HaveCount(3);
        attachments.Select(a => a.FileName).Should().ContainInOrder(
            "segundo.docx", "tercero.csv", "primero.pdf");
        attachments.Select(a => a.CreatedAt).Should().BeInDescendingOrder();

        var segundo = attachments[0];
        segundo.ContentType.Should().Be("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        segundo.SizeBytes.Should().Be(2048);
        segundo.UploadedBy.Should().Be(Uploader2);
        segundo.UploadedByEmail.Should().BeEmpty(); // huérfano → cadena vacía (D8, sin oráculo)

        attachments[1].UploadedByEmail.Should().Be("reporter@fixedfy.test");

        // Sin la clave de storage en la proyección (D4): jamás sale por el detalle.
        var projected = System.Text.Json.JsonSerializer.Serialize(attachments);
        foreach (var attachment in incident.Attachments)
        {
            projected.Should().NotContain(attachment.StorageKey.Value);
        }
    }

    [Fact]
    public async Task Handle_IncidentWithoutAttachments_ReturnsEmptyAttachments()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(new GetIncidentQuery(Member, incident.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Attachments.Should().BeEmpty();
    }
}
