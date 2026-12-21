using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-1 (transición de estado, spec 007): matriz de roles D2 en Application (DECISIÓN RATIFICADA
/// — el Reporter solo confirma cierre y reabre; Agent/TenantAdmin rigen por la máquina D5),
/// 404 uniforme, conflicto paralelo vía update condicional y eventos con From/To.
/// </summary>
public class TransitionIncidentTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid OtherActor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeTenantRoleReader _roles = new();
    private readonly RecordingPublisher _publisher = new();

    private InMemoryIncidentStatusGuard _guard = null!;

    private TransitionIncidentCommandHandler CreateHandler()
    {
        _guard = new InMemoryIncidentStatusGuard(_incidents);
        return new TransitionIncidentCommandHandler(_incidents, _guard, _roles, _tenant, _clock, _publisher);
    }

    private static TransitionIncidentCommand Command(Guid incidentId, string target) =>
        new(Actor, incidentId, target);

    // ------------------------------------------------------------------ Matriz de roles (D2)

    [Fact]
    public async Task Handle_AgentTransitionsOpenToInProgress_AppliesAndPublishesStateChanged()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Agent;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "in-progress"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.From.Should().Be("Open");
        result.Value.Incident.Status.Should().Be(IncidentStatus.InProgress);
        result.Value.Incident.UpdatedAt.Should().Be(Now);

        var domainEvent = _publisher.Published.Should().ContainSingle().Subject.Should().BeOfType<IncidentStateChanged>().Subject;
        domainEvent.IncidentId.Value.Should().Be(incident.Id.Value);
        domainEvent.From.Should().Be(IncidentStatus.Open);
        domainEvent.To.Should().Be(IncidentStatus.InProgress);
        domainEvent.ActorId.Value.Should().Be(Actor);
    }

    [Fact]
    public async Task Handle_TenantAdminUsesFullProfile_MachineRulesOnly()
    {
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Resolved, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.TenantAdmin;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "closed"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Incident.Status.Should().Be(IncidentStatus.Closed);
    }

    [Fact]
    public async Task Handle_ReporterConfirmsClose_Succeeds()
    {
        // US-1/D2: el Reporter confirma el cierre (Resolved→Closed) — 200, auditado con su actor.
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Resolved, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Reporter;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "closed"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Incident.Status.Should().Be(IncidentStatus.Closed);
        _publisher.Published.Should().ContainSingle().Which.Should().BeOfType<IncidentStateChanged>();
    }

    [Fact]
    public async Task Handle_ReporterReopens_Succeeds()
    {
        // US-1/D1: el Reporter reabre (Resolved→Open) — sin estado Reopened propio.
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Resolved, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Reporter;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "open"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.From.Should().Be("Resolved");
        result.Value.Incident.Status.Should().Be(IncidentStatus.Open);
    }

    [Fact]
    public async Task Handle_ReporterRequestsOperatorEdge_ReturnsForbiddenWithoutInvokingDomain()
    {
        // US-1/D2: Reporter sobre Open→InProgress → 403 (Incident.TransitionForbidden). Domain NO
        // se invoca (no puede producir 403 por diseño: no conoce roles) — el estado no muta.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Reporter;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "in-progress"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.TransitionForbidden");
        incident.Status.Should().Be(IncidentStatus.Open); // nada mutó
        _publisher.Published.Should().BeEmpty();
        _guard.Calls.Should().Be(0); // jamás se persiste
    }

    [Fact]
    public async Task Handle_MissingRole_FailsClosedWithForbidden()
    {
        // AGENTS §15: sin membership activa (rol null) → el mismo 403, jamás autorizar.
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Resolved, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = null;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "closed"), default);

        result.Error.Code.Should().Be("Incident.TransitionForbidden");
    }

    // ------------------------------------------------------------------ Máquina D5 (Domain, segunda barrera)

    [Fact]
    public async Task Handle_MachineInvalidTransition_ReturnsInvalidTransition()
    {
        // D5: Closed terminal — reabrir un cerrado → 409 (perfil completo, rige solo la máquina).
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Closed, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Agent;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "open"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        _publisher.Published.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Conflicto paralelo (guard)

    [Fact]
    public async Task Handle_ConcurrentTransition_ReturnsInvalidTransitionWithoutEvents()
    {
        // US-1: dos transiciones paralelas — la perdedora (guard 0 filas) recibe el MISMO código
        // 409 de la máquina, sin estado corrupto y SIN publicar eventos (nada ocurrió).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Agent;
        CreateHandler(); // crea el guard sobre el repositorio
        _guard.ConflictsToReturn = 1;

        var result = await new TransitionIncidentCommandHandler(
                _incidents, _guard, _roles, _tenant, _clock, _publisher)
            .Handle(Command(incident.Id.Value, "in-progress"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        _publisher.Published.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ 404 uniforme (US-1)

    [Fact]
    public async Task Handle_UnknownId_ReturnsNotFoundWithoutRoleLookup()
    {
        // El 404 precede a la matriz de roles: un id inexistente no revela NADA del caller.
        var result = await CreateHandler().Handle(Command(Guid.NewGuid(), "in-progress"), default);

        result.Error.Code.Should().Be("Incident.NotFound");
        _roles.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CrossTenantId_ReturnsSameNotFound()
    {
        // Sin oráculo: el incidente EXISTE, pero del tenant B — desde A es indistinguible.
        var foreign = TestIncidents.Create(TestTenants.TenantB, 1, Now);
        _incidents.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(Command(foreign.Id.Value, "in-progress"), default);

        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new TransitionIncidentCommandHandler(
                _incidents, new InMemoryIncidentStatusGuard(_incidents), _roles, new FakeTenantContext(null), _clock, _publisher)
            .Handle(Command(Guid.NewGuid(), "in-progress"), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
    }

    // ------------------------------------------------------------------ Defensa fail-closed

    [Fact]
    public async Task Handle_UnknownTargetKebab_ReturnsInvalidTargetStatus()
    {
        // El validador FluentValidation lo anticipa (400 del pipeline); el handler re-parsea como
        // defensa en profundidad fail-closed (jamás deriva un estado de un valor no confiable).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[Actor] = TenantRoles.Agent;

        var result = await CreateHandler().Handle(Command(incident.Id.Value, "InProgress"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTargetStatus");
        incident.Status.Should().Be(IncidentStatus.Open);
    }

    [Fact]
    public async Task Handle_DomainEmitsSingleEventWithActorClock()
    {
        // Exactamente un IncidentStateChanged con el actor y el clock inyectados (T1/D10).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        _roles.RolesByUser[OtherActor] = TenantRoles.Agent;

        var result = await new TransitionIncidentCommandHandler(
                _incidents, new InMemoryIncidentStatusGuard(_incidents), _roles, _tenant, _clock, _publisher)
            .Handle(new TransitionIncidentCommand(OtherActor, incident.Id.Value, "in-progress"), default);

        result.IsSuccess.Should().BeTrue();
        var domainEvent = _publisher.Published.Should().ContainSingle().Subject.Should().BeOfType<IncidentStateChanged>().Subject;
        domainEvent.ActorId.Value.Should().Be(OtherActor);
        domainEvent.OccurredAt.Should().Be(Now);
    }
}
