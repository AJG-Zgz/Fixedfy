using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-4 (timeline y ciclo de vida en el detalle, spec 007): <c>assigned-to/assigned-at</c>,
/// conversación con D9 EN LECTURA (los internos solo para callers con
/// <c>Incident:CommentInternal</c> — filtrado de comentarios en Application, flag del timeline
/// para el reader) y timeline proyectado desde <see cref="IIncidentTimelineReader"/>.
/// </summary>
public class GetIncidentLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Agent = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Reporter = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Assignee = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");

    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeIncidentReadEnricher _enricher = new();
    private readonly FakeTenantPermissionReader _permissions = new();
    private readonly FakeIncidentTimelineReader _timeline = new();

    public GetIncidentLifecycleTests()
    {
        _permissions.PermissionsByUser[Agent] = ["Incident:View", "Incident:Comment", "Incident:CommentInternal"];
        _permissions.PermissionsByUser[Reporter] = ["Incident:View", "Incident:Comment"];
    }

    private GetIncidentQueryHandler CreateHandler() =>
        new(_incidents, _enricher, _permissions, _timeline, _tenant);

    private static GetIncidentQuery Query(Guid actor, Guid incidentId) => new(actor, incidentId);

    private Incident SeededIncidentWithConversation()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        TestIncidents.WithComment(incident, Reporter, "Público: sigue fallando", isInternal: false, Now.AddMinutes(1));
        TestIncidents.WithComment(incident, Agent, "Interno: revisar contrato", isInternal: true, Now.AddMinutes(2));
        return incident;
    }

    // ------------------------------------------------------------------ D9 en lectura (US-3/US-4)

    [Fact]
    public async Task Handle_CallerWithInternalPermission_ShowsInternalCommentsAndTimelineFlag()
    {
        var incident = SeededIncidentWithConversation();
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Query(Agent, incident.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Comments.Should().HaveCount(2); // público + interno
        result.Value.Comments.Should().Contain(item => item.IsInternal && item.Body == "Interno: revisar contrato");
        result.Value.Comments.Should().Contain(item => !item.IsInternal && item.Body == "Público: sigue fallando");

        // El flag viaja al reader: Infrastructure filtra las entradas internas del timeline.
        var timelineCall = _timeline.Calls.Should().ContainSingle().Subject;
        timelineCall.IncludeInternal.Should().BeTrue();
        timelineCall.IncidentId.Should().Be(incident.Id.Value);
        timelineCall.OrganizationId.Should().Be(TestTenants.TenantA);
    }

    [Fact]
    public async Task Handle_CallerWithoutInternalPermission_OmitsInternalComments()
    {
        // US-4: un Reporter jamás ve los internos — ni en la conversación (Application) ni vía
        // timeline (flag false al reader). Sin oráculo: el elemento simplemente no está.
        var incident = SeededIncidentWithConversation();
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Query(Reporter, incident.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Comments.Should().ContainSingle()
            .Which.Should().Match<IncidentCommentItem>(item => !item.IsInternal);
        _timeline.Calls.Should().ContainSingle().Which.IncludeInternal.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_TimelineEntries_ArePassedThroughIntoDetail()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        var entries = new List<TimelineEntry>
        {
            new(Now, "IncidentCreated", "reporter@fixedfy.test", "Creó la incidencia"),
            new(Now.AddMinutes(5), "IncidentStateChanged", "agent@fixedfy.test", "Open → InProgress"),
        };
        _timeline.EntriesByIncident[(TestTenants.TenantA, incident.Id.Value)] = entries;

        var result = await CreateHandler().Handle(Query(Agent, incident.Id.Value), default);

        result.Value.Timeline.Should().BeEquivalentTo(entries);
    }

    // ------------------------------------------------------------------ Asignación en el detalle

    [Fact]
    public async Task Handle_AssignedIncident_ExposesAssignedFields()
    {
        var incident = TestIncidents.WithAssignee(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), Assignee, Now.AddMinutes(3));
        _incidents.SeedCommitted([incident]);
        _enricher.UserEmails[Assignee] = "assignee@fixedfy.test";

        var result = await CreateHandler().Handle(Query(Reporter, incident.Id.Value), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AssignedTo.Should().Be(Assignee);
        result.Value.AssignedToEmail.Should().Be("assignee@fixedfy.test"); // T4c: email del asignado en el detalle
        result.Value.AssignedAt.Should().Be(Now.AddMinutes(3));
    }

    [Fact]
    public async Task Handle_UnassignedIncident_AssignedFieldsAreNull()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Query(Reporter, incident.Id.Value), default);

        result.Value.AssignedTo.Should().BeNull();
        result.Value.AssignedToEmail.Should().BeNull(); // T4c: sin asignado → null (jamás cadena vacía)
        result.Value.AssignedAt.Should().BeNull();
        result.Value.Comments.Should().BeEmpty(); // incidente 006 sin conversación
    }
}
