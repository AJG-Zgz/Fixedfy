using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-2 (asignación manual y round-robin, spec 007): self-assignment, D7 AlreadyAssigned con
/// Domain como fuente, 422 uniforme de membresía (sin oráculo), rotación del pool (D3),
/// EmptyAgentPool y el gate de permiso Incident:Assign como segunda barrera.
/// </summary>
public class AssignIncidentTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Agent1 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Agent2 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Admin = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    private static readonly Guid Reporter = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");
    private static readonly Guid ForeignAgent = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000005");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly InMemoryIncidentAssigneeGuard _assigneeGuard;
    private readonly FakeAgentPoolResolver _pool = new();
    private readonly FakeAssignmentCounter _counter = new();
    private readonly FakeTenantPermissionReader _permissions = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow = new(); // grabador: la persistencia va por el scope transaccional (spec 016, US-3)

    public AssignIncidentTests()
    {
        _assigneeGuard = new InMemoryIncidentAssigneeGuard(_incidents);
        // Pool del tenant A (D3): 2 Agents activos; pool extendido = Agents + Admin.
        _pool.AgentsByOrganization[TestTenants.TenantA] = [Agent1, Agent2];
        _pool.AssignableByOrganization[TestTenants.TenantA] = [Agent1, Agent2, Admin];
        // Tenant B: un Agent ajeno (para probar el 422 uniforme sin oráculo).
        _pool.AgentsByOrganization[TestTenants.TenantB] = [ForeignAgent];
        _pool.AssignableByOrganization[TestTenants.TenantB] = [ForeignAgent];

        // Catálogo de permisos del tenant A (roles de 003).
        _permissions.PermissionsByUser[Agent1] = ["Incident:Assign", "Incident:Comment", "Incident:CommentInternal"];
        _permissions.PermissionsByUser[Agent2] = ["Incident:Assign", "Incident:Comment", "Incident:CommentInternal"];
        _permissions.PermissionsByUser[Admin] = ["Incident:Assign", "Incident:Comment", "Incident:CommentInternal"];
        _permissions.PermissionsByUser[Reporter] = ["Incident:Create", "Incident:View", "Incident:Comment"];
    }

    private AssignIncidentCommandHandler CreateHandler() =>
        new(_incidents, _assigneeGuard, _pool, _counter, _permissions, _tenant, _uow, _clock, _publisher);

    private static AssignIncidentCommand Manual(Guid actor, Guid incidentId, Guid assignee) =>
        new(actor, incidentId, assignee, Auto: false);

    private static AssignIncidentCommand Auto(Guid actor, Guid incidentId) =>
        new(actor, incidentId, null, Auto: true);

    // ------------------------------------------------------------------ Manual

    [Fact]
    public async Task Handle_ManualSelfAssignment_SucceedsAndPublishesAssigned()
    {
        // D7: self-assignment permitido; auditado y con evento.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, Agent1), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AssignedTo!.Value.Should().Be(Agent1);
        result.Value.AssignedAt.Should().Be(Now);

        var domainEvent = _publisher.Published.Should().ContainSingle().Subject.Should().BeOfType<IncidentAssigned>().Subject;
        domainEvent.ActorId.Value.Should().Be(Agent1);
        domainEvent.AssigneeId.Value.Should().Be(Agent1);
        _assigneeGuard.Calls.Should().Be(1); // un único commit CONDICIONAL del caso de uso (017/BE-INTEG-01)
    }

    [Fact]
    public async Task Handle_ManualByAdmin_AssignsActiveAgent()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Admin, incident.Id.Value, Agent2), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AssignedTo!.Value.Should().Be(Agent2);
    }

    [Fact]
    public async Task Handle_ManualReporterAssignee_ReturnsUniformInvalidAssignee()
    {
        // US-2: assignee Reporter → 422 UNIFORME (mismo código que inactivo/ajeno, sin oráculo).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, Reporter), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidAssignee");
        _publisher.Published.Should().BeEmpty();
        _assigneeGuard.Calls.Should().Be(0); // nada se persiste (el guard es el único commit)
    }

    [Fact]
    public async Task Handle_ManualForeignAssignee_ReturnsSameInvalidAssignee()
    {
        // Sin oráculo: assignee del tenant B ≡ Reporter ≡ inactivo (mismo 422).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, ForeignAgent), default);

        result.Error.Code.Should().Be("Incident.InvalidAssignee");
    }

    [Fact]
    public async Task Handle_ManualUnknownAssignee_ReturnsSameInvalidAssignee()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, Guid.NewGuid()), default);

        result.Error.Code.Should().Be("Incident.InvalidAssignee");
    }

    [Fact]
    public async Task Handle_ManualAlreadyAssigned_DomainIsTheSourceOfAlreadyAssigned()
    {
        // D7: sin desasignación ni reasignación. El handler invoca Domain DIRECTAMENTE: la fuente
        // del error es el invariante de Domain (409 con precedencia sobre el 422 de membresía).
        var incident = TestIncidents.WithAssignee(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), Agent2, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, Agent1), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AlreadyAssigned");
        result.Error.Description.Should().Contain("already has an assignee"); // descripción de Domain
        _pool.AssignableByOrganization.Should().ContainKey(TestTenants.TenantA); // pool intacto
        _publisher.Published.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Round-robin (D3)

    [Fact]
    public async Task Handle_Auto_RotatesDeterministicallyAcrossTheAgentPool()
    {
        // US-2/D3: asignaciones auto CONSECUTIVAS de la misma categoría rotan el pool (contador
        // (org, categoría): 0→Agent1, 1→Agent2, 2→Agent1). Cada incidente se asigna UNA vez
        // (D7: sin reasignación).
        var category = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
        var firstIncident = TestIncidents.Create(TestTenants.TenantA, 1, Now, categoryId: category);
        var secondIncident = TestIncidents.Create(TestTenants.TenantA, 2, Now, categoryId: category);
        var thirdIncident = TestIncidents.Create(TestTenants.TenantA, 3, Now, categoryId: category);
        _incidents.SeedCommitted([firstIncident, secondIncident, thirdIncident]);
        var handler = CreateHandler();

        var first = await handler.Handle(Auto(Agent1, firstIncident.Id.Value), default);
        var second = await handler.Handle(Auto(Agent1, secondIncident.Id.Value), default);
        var third = await handler.Handle(Auto(Agent1, thirdIncident.Id.Value), default);

        first.Value.AssignedTo!.Value.Should().Be(Agent1);
        second.Value.AssignedTo!.Value.Should().Be(Agent2);
        third.Value.AssignedTo!.Value.Should().Be(Agent1); // el pool es de 2 → mod 2

        _counter.Calls.Should().HaveCount(3);
        _counter.Calls.Should().OnlyContain(call =>
            call.OrganizationId == TestTenants.TenantA
            && call.CategoryId == category
            && call.PoolCount == 2);

        // Transacción EXPLÍCITA (spec 016, US-3): una por asignación, TODAS commiteadas con el
        // scope (índice + asignación van juntos) y el await using siempre dispone.
        _uow.BeginTransactionCalls.Should().Be(3);
        _uow.Transactions.Should().OnlyContain(scope =>
            scope.CommitCalls == 1 && scope.RollbackCalls == 0 && scope.Disposed);
    }

    [Fact]
    public async Task Handle_AutoEmptyPool_ReturnsEmptyAgentPoolWithoutConsumingIndex()
    {
        // D3: tenant sin Agents activos → 422 ANTES de consumir índice (un consumo sin
        // asignación posible desincronizaría la rotación).
        var tenantC = Guid.Parse("33333333-3333-3333-3333-333333333333"); // org sin Agents
        var incident = TestIncidents.Create(tenantC, 1, Now);
        _incidents.SeedCommitted([incident]);
        var tenantCContext = new FakeTenantContext(tenantC);
        var handler = new AssignIncidentCommandHandler(
            _incidents, _assigneeGuard, _pool, _counter, _permissions, tenantCContext, _uow, _clock, _publisher);

        var result = await handler.Handle(Auto(Admin, incident.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.EmptyAgentPool");
        _counter.Calls.Should().BeEmpty();

        // El pool vacío aborta DENTRO del scope (spec 016, US-3): rollback explícito.
        _uow.Transactions.Should().ContainSingle().Which.RollbackCalls.Should().Be(1);
    }

    // ------------------------------------------------------------------ Permiso (segunda barrera)

    [Fact]
    public async Task Handle_ReporterWithoutAssignPermission_ReturnsForbidden()
    {
        // US-2: Reporter intenta asignar → 403 (la política de Api es la primera barrera; el
        // Command re-valida el permiso por BD por petición — AGENTS §14).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Manual(Reporter, incident.Id.Value, Agent1), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AssignForbidden");
        incident.AssignedTo.Should().BeNull();
        _assigneeGuard.Calls.Should().Be(0); // nada se persiste (el guard es el único commit)
    }

    // ------------------------------------------------------------------ Carrera de asignación (017/BE-INTEG-01)

    [Fact]
    public async Task Handle_ParallelAssignmentLostRace_ReturnsAlreadyAssignedWithoutPublishing()
    {
        // Guard de asignación (spec 017/BE-INTEG-01): la perdedora de la carrera afecta 0 filas
        // (otra petición asignó bajo nosotros). Mismo 409 AlreadyAssigned de D7, sin estado
        // corrupto y SIN publicar el IncidentAssigned (nada ocurrió — patrón del status guard).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _assigneeGuard.ConflictsToReturn = 1;

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, Agent2), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AlreadyAssigned");
        _publisher.Published.Should().BeEmpty();

        // La carrera perdida aborta DENTRO del scope (spec 016, US-3): rollback explícito, el
        // commit singular del caso de uso JAMÁS se alcanza.
        var lostScope = _uow.Transactions.Should().ContainSingle().Subject;
        lostScope.RollbackCalls.Should().Be(1);
        lostScope.CommitCalls.Should().Be(0);
        lostScope.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_SecondAssignmentThroughTheGuard_ReturnsAlreadyAssigned()
    {
        // La fila YA asignada en «BD» (ganadora anterior) pliega a 0 filas aunque el agregado
        // local llegara sin asignado: el arbitraje es el guard, no el snapshot del handler.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        TestIncidents.WithAssignee(incident, Agent2, Now); // ganadora previa (misma fila confirmada)
        _assigneeGuard.ConflictsToReturn = 0;

        var result = await CreateHandler().Handle(Manual(Agent1, incident.Id.Value, Agent1), default);

        // Guarda 3 (D7 en memoria) es la primera barrera aquí; el guard no llega a invocarse.
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AlreadyAssigned");
        _assigneeGuard.Calls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_AutoAssignment_RacesThroughTheAssigneeGuardToo()
    {
        // Round-robin pierde la carrera igual que la manual: mismo 409, sin eventos.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _assigneeGuard.ConflictsToReturn = 1;

        var result = await CreateHandler().Handle(Auto(Agent1, incident.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AlreadyAssigned");
        _counter.Calls.Should().HaveCount(1); // el índice se consumió (pool no vacío), el guard falló
        _publisher.Published.Should().BeEmpty();

        // Carrera perdida en round-robin (spec 016, US-3): el rollback del scope DESHACE el
        // consumo del índice — la rotación queda intacta.
        var lostScope = _uow.Transactions.Should().ContainSingle().Subject;
        lostScope.RollbackCalls.Should().Be(1);
        lostScope.CommitCalls.Should().Be(0);
    }

    // ------------------------------------------------------------------ 404 uniforme (US-2)

    [Fact]
    public async Task Handle_UnknownId_ReturnsNotFoundWithoutPermissionLookup()
    {
        var result = await CreateHandler().Handle(Manual(Agent1, Guid.NewGuid(), Agent1), default);

        result.Error.Code.Should().Be("Incident.NotFound");
        _permissions.Calls.Should().BeEmpty(); // el 404 precede al permiso
    }

    [Fact]
    public async Task Handle_CrossTenantId_ReturnsSameNotFound()
    {
        var foreign = TestIncidents.Create(TestTenants.TenantB, 1, Now);
        _incidents.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(Manual(Agent1, foreign.Id.Value, Agent1), default);

        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new AssignIncidentCommandHandler(
                _incidents, _assigneeGuard, _pool, _counter, _permissions, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Auto(Agent1, Guid.NewGuid()), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
    }
}
