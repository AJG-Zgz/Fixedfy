using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-2 (lista paginada del board compartido, D3): orden <c>created-at</c> DESC determinista,
/// paginación con total para <c>X-Total-Count</c>, enriquecimiento por join (D6/D8), items SIN
/// descripción y aislamiento de tenant.
/// </summary>
public class ListIncidentsTests
{
    private static readonly DateTimeOffset Base = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeIncidentReadEnricher _enricher = new();

    private ListIncidentsQueryHandler CreateHandler() => new(_incidents, _enricher, _tenant);

    private static ListIncidentsQuery Query(int page = 1, int pageSize = 20) =>
        new(Actor, page, pageSize);

    // ------------------------------------------------------------------ Orden y paginación

    [Fact]
    public async Task Handle_ReturnsItemsOrderedByCreatedAtDescending()
    {
        // El fake NO ordena (contrato del puerto): la inserción 1,2,3 llega en orden natural y
        // Application debe reordenar por CreatedAt DESC (más nuevas primero, US-2).
        _incidents.SeedCommitted([
            TestIncidents.Create(TestTenants.TenantA, 1, Base.AddMinutes(1)),
            TestIncidents.Create(TestTenants.TenantA, 2, Base.AddMinutes(3)),
            TestIncidents.Create(TestTenants.TenantA, 3, Base.AddMinutes(2)),
        ]);

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.Reference).Should().Equal("INC-000003", "INC-000004", "INC-000002");
    }

    [Fact]
    public async Task Handle_SameCreatedAt_BreaksTieByReferenceDescending()
    {
        // Desempate determinista (dual-BD, sin collations): referencia más alta primero.
        _incidents.SeedCommitted([
            TestIncidents.Create(TestTenants.TenantA, 1, Base),
            TestIncidents.Create(TestTenants.TenantA, 2, Base),
        ]);

        var result = await CreateHandler().Handle(Query(), default);

        result.Value.Items.Select(item => item.Reference).Should().Equal("INC-000003", "INC-000002");
    }

    [Fact]
    public async Task Handle_Pagination_ReturnsSliceWithTotal()
    {
        _incidents.SeedCommitted(Enumerable.Range(1, 3)
            .Select(index => TestIncidents.Create(TestTenants.TenantA, index, Base.AddMinutes(index)))
            .ToArray());

        var result = await CreateHandler().Handle(Query(page: 1, pageSize: 2), default);

        result.Value.Items.Should().HaveCount(2);
        result.Value.Total.Should().Be(3); // total completo del tenant → X-Total-Count
        result.Value.Page.Should().Be(1);
        result.Value.PageSize.Should().Be(2);
    }

    [Fact]
    public async Task Handle_Pagination_SecondPageReturnsRemainder()
    {
        _incidents.SeedCommitted(Enumerable.Range(1, 3)
            .Select(index => TestIncidents.Create(TestTenants.TenantA, index, Base.AddMinutes(index)))
            .ToArray());

        var result = await CreateHandler().Handle(Query(page: 2, pageSize: 2), default);

        result.Value.Items.Should().HaveCount(1);
        result.Value.Total.Should().Be(3);
    }

    [Fact]
    public async Task Handle_EmptyTenant_ReturnsEmptyPageWithZeroTotal()
    {
        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().BeEmpty();
        result.Value.Total.Should().Be(0);
        result.Value.Page.Should().Be(1);
        result.Value.PageSize.Should().Be(20);
    }

    // ------------------------------------------------------------------ Enriquecimiento (D6/D8)

    [Fact]
    public async Task Handle_MapsEntityFieldsAndEnrichmentIntoItems()
    {
        var incident = TestIncidents.Create(
            TestTenants.TenantA, 4, Base, title: "Impresora atascada");
        _incidents.SeedCommitted([incident]);
        _enricher.CategoryNames[incident.CategoryId.Value] = "Soporte";
        _enricher.PriorityNames[incident.PriorityId.Value] = "Alta";
        _enricher.UserEmails[incident.CreatedBy.Value] = "reporter@fixedfy.test";

        var result = await CreateHandler().Handle(Query(), default);

        var item = result.Value.Items.Should().ContainSingle().Subject;
        item.Id.Should().Be(incident.Id.Value);
        item.Reference.Should().Be("INC-000005");
        item.Title.Should().Be("Impresora atascada");
        item.Status.Should().Be("Open"); // T4 lo emite kebab-case ("open")
        item.CategoryId.Should().Be(incident.CategoryId.Value);
        item.CategoryName.Should().Be("Soporte");
        item.PriorityId.Should().Be(incident.PriorityId.Value);
        item.PriorityName.Should().Be("Alta");
        item.CreatedBy.Should().Be(incident.CreatedBy.Value);
        item.CreatedByEmail.Should().Be("reporter@fixedfy.test");
        item.CreatedAt.Should().Be(Base);
    }

    [Fact]
    public async Task Handle_UnresolvedEnrichmentIds_FallbackToEmptyStrings()
    {
        // Dato huérfano (id sin resolución dentro del tenant): cadena vacía, nunca cross-tenant.
        _incidents.SeedCommitted([TestIncidents.Create(TestTenants.TenantA, 1, Base)]);

        var result = await CreateHandler().Handle(Query(), default);

        var item = result.Value.Items.Should().ContainSingle().Subject;
        item.CategoryName.Should().BeEmpty();
        item.PriorityName.Should().BeEmpty();
        item.CreatedByEmail.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ExposesAssignmentFieldsInItems()
    {
        // 007 US-2: la lista gana assigned-to (id) y assigned-to-email (join en lectura, D8);
        // un incidente sin asignar los expone null/vacío.
        var assigned = TestIncidents.WithAssignee(
            TestIncidents.Create(TestTenants.TenantA, 1, Base.AddMinutes(1)), Guid.Parse("aaaaaaaa-0000-0000-0000-000000000009"), Base);
        var unassigned = TestIncidents.Create(TestTenants.TenantA, 2, Base);
        _incidents.SeedCommitted([assigned, unassigned]);
        _enricher.UserEmails[Guid.Parse("aaaaaaaa-0000-0000-0000-000000000009")] = "agent@fixedfy.test";

        var result = await CreateHandler().Handle(Query(), default);

        var assignedItem = result.Value.Items.Should().Contain(item => item.Id == assigned.Id.Value).Subject;
        assignedItem.AssignedTo.Should().Be(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000009"));
        assignedItem.AssignedToEmail.Should().Be("agent@fixedfy.test");

        var unassignedItem = result.Value.Items.Should().Contain(item => item.Id == unassigned.Id.Value).Subject;
        unassignedItem.AssignedTo.Should().BeNull();
        unassignedItem.AssignedToEmail.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_EnrichesOnlyTheRequestedPage()
    {
        _incidents.SeedCommitted(Enumerable.Range(1, 3)
            .Select(index => TestIncidents.Create(TestTenants.TenantA, index, Base.AddMinutes(index)))
            .ToArray());

        await CreateHandler().Handle(Query(page: 1, pageSize: 2), default);

        var call = _enricher.Calls.Should().ContainSingle().Subject;
        call.OrganizationId.Should().Be(TestTenants.TenantA); // lote acotado al tenant (AGENTS §15)
        call.IncidentIds.Should().HaveCount(2); // solo la página pedida, no todo el tenant
    }

    // ------------------------------------------------------------------ Contrato US-2 (sin descripción)

    [Fact]
    public void IncidentListItem_HasNoDescriptionProperty_ByContract()
    {
        // US-2: la descripción Markdown se excluye de la lista (solo en el detalle US-3).
        typeof(IncidentListItem).GetProperty("Description").Should().BeNull();
        typeof(IncidentDetail).GetProperty("Description").Should().NotBeNull();
    }

    // ------------------------------------------------------------------ Tenant (AGENTS §15)

    [Fact]
    public async Task Handle_TenantIsolation_NeverReturnsOtherTenantIncidents()
    {
        _incidents.SeedCommitted([
            TestIncidents.Create(TestTenants.TenantB, 1, Base.AddMinutes(1)),
            TestIncidents.Create(TestTenants.TenantB, 2, Base.AddMinutes(2)),
        ]);

        var result = await CreateHandler().Handle(Query(), default);

        result.Value.Items.Should().BeEmpty(); // A jamás ve B (US-2, aislamiento obligatorio)
        result.Value.Total.Should().Be(0);
        _enricher.Calls.Should().ContainSingle().Which.OrganizationId.Should().Be(TestTenants.TenantA);
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new ListIncidentsQueryHandler(_incidents, _enricher, new FakeTenantContext(null))
            .Handle(Query(), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _enricher.Calls.Should().BeEmpty();
    }
}
