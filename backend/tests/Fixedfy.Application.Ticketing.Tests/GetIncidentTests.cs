using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-3 (detalle read-only, D7): cuerpo completo con descripción, mismo enriquecimiento que la
/// lista y 404 UNIFORME — id inexistente y de otro tenant devuelven el MISMO error (sin oráculo).
/// </summary>
public class GetIncidentTests
{
    private static readonly DateTimeOffset Base = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeIncidentReadEnricher _enricher = new();
    private readonly FakeTenantPermissionReader _permissions = new();
    private readonly FakeIncidentTimelineReader _timeline = new();

    private GetIncidentQueryHandler CreateHandler() =>
        new(_incidents, _enricher, _permissions, _timeline, _tenant);

    private static GetIncidentQuery Query(Guid incidentId) => new(Actor, incidentId);

    [Fact]
    public async Task Handle_ExistingTenantIncident_ReturnsDetailWithDescriptionAndEnrichment()
    {
        var incident = TestIncidents.Create(
            TestTenants.TenantA, 1, Base, title: "Impresora atascada", description: "# Falla\nNo imprime");
        _incidents.SeedCommitted([incident]);
        _enricher.CategoryNames[incident.CategoryId.Value] = "Soporte";
        _enricher.PriorityNames[incident.PriorityId.Value] = "Alta";
        _enricher.UserEmails[incident.CreatedBy.Value] = "reporter@fixedfy.test";

        var result = await CreateHandler().Handle(Query(incident.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        var detail = result.Value;
        detail.Id.Should().Be(incident.Id.Value);
        detail.Reference.Should().Be("INC-000002");
        detail.Title.Should().Be("Impresora atascada");
        detail.Description.Should().Be("# Falla\nNo imprime"); // Markdown crudo (D2; render seguro = presentación)
        detail.Status.Should().Be("Open");
        detail.CategoryName.Should().Be("Soporte");
        detail.PriorityName.Should().Be("Alta");
        detail.CreatedByEmail.Should().Be("reporter@fixedfy.test");
        detail.CreatedAt.Should().Be(Base);
        detail.UpdatedAt.Should().BeNull(); // sin mutaciones en 006 (D5)
    }

    [Fact]
    public async Task Handle_EnrichesWithSingleIncidentBatch()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Base);
        _incidents.SeedCommitted([incident]);

        await CreateHandler().Handle(Query(incident.Id.Value), default);

        var call = _enricher.Calls.Should().ContainSingle().Subject;
        call.OrganizationId.Should().Be(TestTenants.TenantA);
        call.IncidentIds.Should().ContainSingle().Which.Should().Be(incident.Id.Value);
    }

    [Fact]
    public async Task Handle_UnknownId_ReturnsIncidentNotFound()
    {
        var result = await CreateHandler().Handle(Query(Guid.NewGuid()), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_CrossTenantId_ReturnsSameNotFound()
    {
        // Sin oráculo: el incidente EXISTE, pero del tenant B — desde A es indistinguible de un
        // id inexistente (US-3, test de aislamiento obligatorio).
        var foreign = TestIncidents.Create(TestTenants.TenantB, 1, Base);
        _incidents.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(Query(foreign.Id.Value), default);

        result.Error.Code.Should().Be("Incident.NotFound");
        _enricher.Calls.Should().BeEmpty(); // jamás se enriquece una fila cross-tenant
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new GetIncidentQueryHandler(
                _incidents, _enricher, _permissions, _timeline, new FakeTenantContext(null))
            .Handle(Query(Guid.NewGuid()), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _enricher.Calls.Should().BeEmpty();
    }
}
