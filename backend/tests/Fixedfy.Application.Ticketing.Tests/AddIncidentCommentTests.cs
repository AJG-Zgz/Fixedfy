using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-3 (comentarios públicos e internos, spec 007): hija SOLO vía raíz, D9 (interno exige
/// <c>Incident:CommentInternal</c> → 403), D8 (bloqueados en Closed → 409), errores de forma del
/// VO CommentBody propagados (→ 400) y evento IncidentCommented SIN el cuerpo (sin PII).
/// </summary>
public class AddIncidentCommentTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Agent = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Reporter = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly FakeTenantPermissionReader _permissions = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public AddIncidentCommentTests()
    {
        // Roles de 003: Reporter puede comentar PÚBLICO pero no interno (D9); Agent ambos.
        _permissions.PermissionsByUser[Agent] = ["Incident:Comment", "Incident:CommentInternal"];
        _permissions.PermissionsByUser[Reporter] = ["Incident:Comment"];

        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria.
        _uow = new FakeUnitOfWork(_incidents.SaveChangesAsync);
    }

    private AddIncidentCommentCommandHandler CreateHandler() =>
        new(_incidents, _permissions, _tenant, _uow, _clock, _publisher);

    private static AddIncidentCommentCommand Command(Guid actor, Guid incidentId, string body, bool IsInternal) =>
        new(actor, incidentId, body, IsInternal);

    [Fact]
    public async Task Handle_PublicCommentByReporter_SucceedsAndPublishesCommented()
    {
        // US-3: un comentario SIN marca es siempre público (visible para todos los members).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Command(Reporter, incident.Id.Value, "  Sigue sin imprimir  ", IsInternal: false), default);

        result.IsSuccess.Should().BeTrue();
        var comment = result.Value;
        comment.Body.Value.Should().Be("Sigue sin imprimir"); // recortado (VO)
        comment.IsInternal.Should().BeFalse();
        comment.CreatedAt.Should().Be(Now);
        incident.Comments.Should().ContainSingle().Which.Id.Value.Should().Be(comment.Id.Value);

        var domainEvent = _publisher.Published.Should().ContainSingle().Subject.Should().BeOfType<IncidentCommented>().Subject;
        domainEvent.CommentId.Value.Should().Be(comment.Id.Value);
        domainEvent.AuthorId.Value.Should().Be(Reporter);
        domainEvent.IsInternal.Should().BeFalse();
        _uow.CommitCalls.Should().Be(1); // commit único del caso de uso
    }

    [Fact]
    public async Task Handle_InternalCommentWithPermission_Succeeds()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Command(Agent, incident.Id.Value, "Nota interna del equipo", IsInternal: true), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.IsInternal.Should().BeTrue();
        _publisher.Published.Should().ContainSingle().Which.Should().BeOfType<IncidentCommented>()
            .Which.IsInternal.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_InternalCommentWithoutPermission_ReturnsForbidden()
    {
        // US-3/D9: Reporter con is-internal → 403 (semántica de PERMISO, no de forma). Domain NO
        // se invoca: nada se comenta ni se persiste.
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Command(Reporter, incident.Id.Value, "Intento de interna", IsInternal: true), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InternalCommentForbidden");
        incident.Comments.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CommentOnClosed_ReturnsInvalidTransition()
    {
        // D8: comentarios bloqueados en Closed — el MISMO código Incident.InvalidTransition que
        // la máquina (el historial queda congelado); T4 → 409.
        var incident = TestIncidents.InStatus(
            TestIncidents.Create(TestTenants.TenantA, 1, Now), IncidentStatus.Closed, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Command(Agent, incident.Id.Value, "Tarde", IsInternal: false), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Comments.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_EmptyBody_PropagatesCommentBodyEmpty()
    {
        // El validador FluentValidation anticipa el 400; el handler propaga el error del VO como
        // segunda barrera (defensa en profundidad).
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);

        var result = await CreateHandler().Handle(Command(Agent, incident.Id.Value, "   ", IsInternal: false), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.Empty");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_TooLongBody_PropagatesCommentBodyTooLong()
    {
        var incident = TestIncidents.Create(TestTenants.TenantA, 1, Now);
        _incidents.SeedCommitted([incident]);
        var body = new string('x', CommentBody.MaxLength + 1);

        var result = await CreateHandler().Handle(Command(Agent, incident.Id.Value, body, IsInternal: false), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.TooLong");
    }

    [Fact]
    public async Task Handle_UnknownId_ReturnsNotFound()
    {
        var result = await CreateHandler().Handle(Command(Agent, Guid.NewGuid(), "Hola", IsInternal: false), default);

        result.Error.Code.Should().Be("Incident.NotFound");
    }

    [Fact]
    public async Task Handle_CrossTenantId_ReturnsSameNotFound()
    {
        // Sin oráculo: el incidente EXISTE, pero del tenant B — indistinguible de inexistente.
        var foreign = TestIncidents.Create(TestTenants.TenantB, 1, Now);
        _incidents.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(Command(Agent, foreign.Id.Value, "Hola", IsInternal: false), default);

        result.Error.Code.Should().Be("Incident.NotFound");
        _permissions.Calls.Should().BeEmpty(); // jamás se evalúa permiso sobre filas cross-tenant
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new AddIncidentCommentCommandHandler(
                _incidents, _permissions, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Command(Agent, Guid.NewGuid(), "Hola", IsInternal: false), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
    }
}
