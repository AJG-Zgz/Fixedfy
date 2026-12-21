using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-2 (descarga de adjuntos, spec 008/D5 + ENMIENDA 1): lookup por (incidente, attachmentId)
/// — incidente tenant-scoped vía <see cref="IIncidentRepository.GetAsync"/> (patrón de
/// <see cref="GetIncidentQuery"/>) + permiso <c>Incident:View</c> por BD por petición; la hija
/// se busca DENTRO de la raíz. 404 UNIFORME para incidente inexistente ≡ cross-tenant ≡
/// attachmentId ajeno/inexistente ≡ caller sin permiso (sin oráculo). El resultado incluye el
/// <c>StorageKey</c> como dato interno de Api (jamás serializado) y el STREAM lo abre la Api
/// (T4) con <c>IFileStorage.OpenReadAsync</c> — la query devuelve solo metadatos.
/// </summary>
public class DownloadAttachmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Member = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Outsider = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly string Key = "0f1e2d3c4b5a69788796a5b4c3d2e1f0a9b8c7d6e5f4a3b2c1d0e9f8a7b6c5d4";

    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeTenantPermissionReader _permissions = new();

    public DownloadAttachmentTests()
    {
        _permissions.PermissionsByUser[Member] = ["Incident:View"];
    }

    private DownloadAttachmentQueryHandler CreateHandler() =>
        new(_incidents, _permissions, _tenant);

    private Incident SeedIncident(Guid organizationId, Guid uploader, string fileName = "informe.pdf")
    {
        var incident = TestIncidents.Create(organizationId, 1, Now);
        TestIncidents.WithAttachment(
            incident, fileName, "application/pdf", 2048, uploader, Now.AddSeconds(1), Key);
        _incidents.SeedCommitted([incident]);
        return incident;
    }

    private DownloadAttachmentQuery Query(Guid actor, Guid incidentId, Guid attachmentId) =>
        new(actor, incidentId, attachmentId);

    [Fact]
    public async Task Handle_KnownPairWithViewPermission_ReturnsMetadataWithInternalStorageKey()
    {
        var incident = SeedIncident(TestTenants.TenantA, Member);
        var attachmentId = incident.Attachments.Single().Id.Value;

        var result = await CreateHandler().Handle(Query(Member, incident.Id.Value, attachmentId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AttachmentId.Should().Be(attachmentId);
        result.Value.IncidentId.Should().Be(incident.Id.Value);
        result.Value.FileName.Should().Be("informe.pdf");
        result.Value.ContentType.Should().Be("application/pdf");
        result.Value.SizeBytes.Should().Be(2048);
        // Dato INTERNO de Api (D4 + Enmienda 1): la clave opaca viaja en el record para
        // IFileStorage.OpenReadAsync, pero JAMÁS se serializa (la Api compone su propio cuerpo).
        result.Value.StorageKey.Should().Be(Key);
        // El lookup SIEMPRE va acotado por la organización del contexto autenticado (AGENTS §15).
        _incidents.Committed(TestTenants.TenantA).Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_UnknownIncident_ReturnsUniformNotFound()
    {
        var result = await CreateHandler().Handle(Query(Member, Guid.NewGuid(), Guid.NewGuid()), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_CrossTenantIncident_ReturnsUniformNotFound()
    {
        // Aislamiento estricto (US-2/D5): el incidente de B es indistinguible de uno inexistente
        // para A — el repositorio solo ve filas de la organización del contexto.
        var foreignIncident = SeedIncident(TestTenants.TenantB, Member);
        var attachmentId = foreignIncident.Attachments.Single().Id.Value;

        var result = await CreateHandler().Handle(Query(Member, foreignIncident.Id.Value, attachmentId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_UnknownAttachmentId_ReturnsUniformNotFound()
    {
        var incident = SeedIncident(TestTenants.TenantA, Member);

        var result = await CreateHandler().Handle(Query(Member, incident.Id.Value, Guid.NewGuid()), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_AttachmentOfAnotherIncidentSameTenant_ReturnsUniformNotFound()
    {
        // Enmienda 1 (sin oráculo de pertenencia): un attachmentId de OTRA incidencia del MISMO
        // tenant no está en esta raíz — el mismo 404 que "inexistente" (la pertenencia la fija
        // el agregado, no un join externo).
        var first = SeedIncident(TestTenants.TenantA, Member);
        var second = SeedIncident(TestTenants.TenantA, Member);
        var attachmentId = second.Attachments.Single().Id.Value;

        var result = await CreateHandler().Handle(Query(Member, first.Id.Value, attachmentId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_CallerWithoutViewPermission_ReturnsUniformNotFound()
    {
        var incident = SeedIncident(TestTenants.TenantA, Member);
        var attachmentId = incident.Attachments.Single().Id.Value;

        var result = await CreateHandler().Handle(Query(Outsider, incident.Id.Value, attachmentId), default);

        // El MISMO 404: sin permiso ≡ inexistente (sin oráculo de existencia ni de permiso).
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }
}
