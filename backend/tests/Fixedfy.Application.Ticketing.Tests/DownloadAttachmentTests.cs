using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-2 (descarga de adjuntos, spec 008/D5): lookup tenant-scoped por clave opaca + permiso
/// <c>Incident:View</c> por BD por petición → metadatos; 404 UNIFORME para inexistente ≡
/// cross-tenant ≡ clave malformada ≡ caller sin permiso (sin oráculo). El STREAM lo abre la
/// Api (T4) con <c>IFileStorage.OpenReadAsync</c> — la query devuelve solo metadatos.
/// </summary>
public class DownloadAttachmentTests
{
    private static readonly Guid Member = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Outsider = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly string Key = "0f1e2d3c4b5a69788796a5b4c3d2e1f0a9b8c7d6e5f4a3b2c1d0e9f8a7b6c5d4";

    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryAttachmentReader _attachments = new();
    private readonly FakeTenantPermissionReader _permissions = new();

    public DownloadAttachmentTests()
    {
        _permissions.PermissionsByUser[Member] = ["Incident:View"];
    }

    private DownloadAttachmentQueryHandler CreateHandler() =>
        new(_attachments, _permissions, _tenant);

    private DownloadAttachmentQuery Query(Guid actor, string key) => new(actor, key);

    [Fact]
    public async Task Handle_KnownKeyWithViewPermission_ReturnsMetadata()
    {
        var download = new Fixedfy.Application.Ticketing.Ports.AttachmentDownload(
            Guid.NewGuid(), Guid.NewGuid(), "informe.pdf", "application/pdf", 2048);
        _attachments.Seed(TestTenants.TenantA, Key, download);

        var result = await CreateHandler().Handle(Query(Member, Key), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(download);
        // El lookup SIEMPRE va acotado por la organización del contexto autenticado (AGENTS §15).
        _attachments.Calls.Should().ContainSingle().Which.OrganizationId.Should().Be(TestTenants.TenantA);
    }

    [Fact]
    public async Task Handle_UnknownKey_ReturnsUniformNotFound()
    {
        var result = await CreateHandler().Handle(Query(Member, Key), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_CrossTenantKey_ReturnsUniformNotFound()
    {
        // Aislamiento estricto (US-2/D5): la clave de B es indistinguible de una inexistente
        // para A — el lector solo ve filas de la organización del contexto.
        var download = new Fixedfy.Application.Ticketing.Ports.AttachmentDownload(
            Guid.NewGuid(), Guid.NewGuid(), "informe.pdf", "application/pdf", 2048);
        _attachments.Seed(TestTenants.TenantB, Key, download);

        var result = await CreateHandler().Handle(Query(Member, Key), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_MalformedKey_ReturnsUniformNotFoundWithoutReaderCall()
    {
        // Forma de la clave ANTES del lookup: malformada ⇒ "no existió jamás" (sin oráculo y
        // sin tocar el lector — defensa de traversing verificada en la ruta de descarga).
        var result = await CreateHandler().Handle(Query(Member, "../etc/passwd"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
        _attachments.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CallerWithoutViewPermission_ReturnsUniformNotFound()
    {
        var download = new Fixedfy.Application.Ticketing.Ports.AttachmentDownload(
            Guid.NewGuid(), Guid.NewGuid(), "informe.pdf", "application/pdf", 2048);
        _attachments.Seed(TestTenants.TenantA, Key, download);

        var result = await CreateHandler().Handle(Query(Outsider, Key), default);

        // El MISMO 404: sin permiso ≡ inexistente (sin oráculo de existencia ni de permiso).
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }
}
