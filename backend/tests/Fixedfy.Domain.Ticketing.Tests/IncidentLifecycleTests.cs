using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del ciclo de vida de la raíz <c>Incident</c> (spec 007, T1; US-1/US-2/US-3 en
/// Domain): máquina de estados D5 vía <c>TransitionTo</c>, matriz de roles D2 codificada
/// como flags de perfil, asignación D7 y comentarios D8/D9 como hijas vía raíz.
///
/// Codificación del perfil (decisión T1, Application la resuelve por petición): Agent/Admin
/// llegan con ambos flags <c>true</c> (perfil completo — rige solo la máquina D5); un
/// Reporter llega con el flag de la arista solicitada en <c>true</c> y el resto en
/// <c>false</c> (Resolved→Closed ⇒ canConfirmClose; Resolved→Open ⇒ canReopen), de modo que
/// con perfil no completo las únicas aristas alcanzables son esas dos. El fallo de perfil y
/// el de máquina comparten el código <c>Incident.InvalidTransition</c> (sin oráculo de rol).
/// </summary>
public class IncidentLifecycleTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly OrganizationId Organization = OrganizationId.From(Guid.NewGuid());
    private static readonly CategoryId Category = CategoryId.From(Guid.NewGuid());
    private static readonly PriorityId Priority = PriorityId.From(Guid.NewGuid());
    private static readonly ActorId Reporter = ActorId.From(Guid.NewGuid());
    private static readonly ActorId Agent = ActorId.From(Guid.NewGuid());

    /// <summary>Resolución de estados por su valor persistible para las teorías de la matriz.</summary>
    private static IncidentStatus Parse(string value) => value switch
    {
        IncidentStatus.OpenValue => IncidentStatus.Open,
        IncidentStatus.InProgressValue => IncidentStatus.InProgress,
        IncidentStatus.ResolvedValue => IncidentStatus.Resolved,
        IncidentStatus.ClosedValue => IncidentStatus.Closed,
        _ => throw new InvalidOperationException("Estado no soportado por el test"),
    };

    private static Incident NewOpenIncident()
    {
        var result = Incident.Create(Organization, "INC-000001", "Impresora atascada", "## Pasos", Category, Priority, Reporter, Clock);
        result.IsSuccess.Should().BeTrue();
        var incident = result.Value;
        incident.ClearDomainEvents(); // aislamos los eventos de la operación bajo test
        return incident;
    }

    /// <summary>Incidente llevado al estado indicado con el perfil completo (Agent/Admin), eventos de preparación limpiados.</summary>
    private static Incident NewIncidentIn(string status)
    {
        var incident = NewOpenIncident();
        if (status == IncidentStatus.OpenValue)
            return incident;

        incident.TransitionTo(IncidentStatus.InProgress, true, true, Agent, Clock).IsSuccess.Should().BeTrue();
        if (status == IncidentStatus.InProgressValue)
        {
            incident.ClearDomainEvents();
            return incident;
        }

        incident.TransitionTo(IncidentStatus.Resolved, true, true, Agent, Clock).IsSuccess.Should().BeTrue();
        if (status == IncidentStatus.ResolvedValue)
        {
            incident.ClearDomainEvents();
            return incident;
        }

        incident.TransitionTo(IncidentStatus.Closed, true, true, Agent, Clock).IsSuccess.Should().BeTrue();
        incident.ClearDomainEvents();
        return incident;
    }

    // ============================================================ US-1: Transición (máquina D5)

    [Fact]
    public void Incident_TransitionTo_OpenToInProgress_ChangesStatusAndEmitsExactEvent()
    {
        var incident = NewOpenIncident();

        var result = incident.TransitionTo(IncidentStatus.InProgress, true, true, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Status.Should().Be(IncidentStatus.InProgress);
        incident.UpdatedAt.Should().Be(Clock.UtcNow);

        var changed = incident.DomainEvents.OfType<IncidentStateChanged>().Should().ContainSingle().Subject;
        changed.IncidentId.Should().Be(incident.Id);
        changed.OrganizationId.Should().Be(Organization);
        changed.From.Should().Be(IncidentStatus.Open);
        changed.To.Should().Be(IncidentStatus.InProgress);
        changed.ActorId.Should().Be(Agent);
        changed.OccurredAt.Should().Be(Clock.UtcNow);
        incident.DomainEvents.Should().HaveCount(1); // exactamente el evento de la operación
    }

    [Fact]
    public void Incident_TransitionTo_InProgressToResolved_ChangesStatusAndEmitsExactEvent()
    {
        var incident = NewIncidentIn(IncidentStatus.InProgressValue);

        var result = incident.TransitionTo(IncidentStatus.Resolved, true, true, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Status.Should().Be(IncidentStatus.Resolved);

        var changed = incident.DomainEvents.OfType<IncidentStateChanged>().Should().ContainSingle().Subject;
        changed.From.Should().Be(IncidentStatus.InProgress);
        changed.To.Should().Be(IncidentStatus.Resolved);
        changed.ActorId.Should().Be(Agent);
        changed.OccurredAt.Should().Be(Clock.UtcNow);
        incident.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Incident_TransitionTo_ResolvedToClosed_ChangesStatusAndEmitsExactEvent()
    {
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.TransitionTo(IncidentStatus.Closed, true, true, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Status.Should().Be(IncidentStatus.Closed);

        var changed = incident.DomainEvents.OfType<IncidentStateChanged>().Should().ContainSingle().Subject;
        changed.From.Should().Be(IncidentStatus.Resolved);
        changed.To.Should().Be(IncidentStatus.Closed);
        incident.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Incident_TransitionTo_ResolvedToOpen_ReopensWithExactEvent()
    {
        // Reapertura (D1): sin estado Reopened propio, el ticket vuelve a Open.
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.TransitionTo(IncidentStatus.Open, true, true, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Status.Should().Be(IncidentStatus.Open);

        var changed = incident.DomainEvents.OfType<IncidentStateChanged>().Should().ContainSingle().Subject;
        changed.From.Should().Be(IncidentStatus.Resolved);
        changed.To.Should().Be(IncidentStatus.Open);
        incident.DomainEvents.Should().HaveCount(1);
    }

    [Theory]
    [InlineData("Open", "Resolved")]
    [InlineData("Open", "Closed")]
    [InlineData("Open", "Open")]
    [InlineData("InProgress", "Open")]
    [InlineData("InProgress", "Closed")]
    [InlineData("InProgress", "InProgress")]
    [InlineData("Resolved", "InProgress")]
    [InlineData("Resolved", "Resolved")]
    [InlineData("Closed", "Open")] // Closed es terminal: la reapertura solo cabe desde Resolved (US-1)
    [InlineData("Closed", "InProgress")]
    [InlineData("Closed", "Resolved")]
    [InlineData("Closed", "Closed")]
    public void Incident_TransitionTo_WithInvalidMachineEdge_ReturnsInvalidTransitionWithoutSideEffects(string from, string to)
    {
        var incident = NewIncidentIn(from);
        var statusBefore = incident.Status;

        var result = incident.TransitionTo(Parse(to), true, true, Agent, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Status.Should().Be(statusBefore); // sin mutación
        incident.DomainEvents.Should().BeEmpty();  // sin evento
    }

    [Fact]
    public void Incident_TransitionTo_WithNullTarget_FailsClosed()
    {
        var incident = NewOpenIncident();

        var result = incident.TransitionTo(null, true, true, Agent, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Status.Should().Be(IncidentStatus.Open);
        incident.DomainEvents.Should().BeEmpty();
    }

    // ============================================================== US-1: Matriz de roles (D2)

    [Fact]
    public void Incident_TransitionTo_ReporterProfile_ConfirmsClose()
    {
        // Codificación por petición de Application (T1): Reporter ⇒ solo el flag de la
        // arista solicitada en true (canConfirmClose), el resto false.
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.TransitionTo(IncidentStatus.Closed, canConfirmClose: true, canReopen: false, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Status.Should().Be(IncidentStatus.Closed);
        incident.DomainEvents.OfType<IncidentStateChanged>().Should().ContainSingle();
    }

    [Fact]
    public void Incident_TransitionTo_ReporterProfile_Reopens()
    {
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.TransitionTo(IncidentStatus.Open, canConfirmClose: false, canReopen: true, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Status.Should().Be(IncidentStatus.Open);
        incident.DomainEvents.OfType<IncidentStateChanged>().Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Incident_TransitionTo_RestrictedProfile_CannotStartProgress_ReturnsInvalidTransition(bool canConfirmClose, bool canReopen)
    {
        // Reporter NO puede Open→InProgress (D2): con perfil no completo la única arista
        // alcanzable es su flag; el fallo comparte código con la máquina (sin oráculo de rol).
        var incident = NewOpenIncident();

        var result = incident.TransitionTo(IncidentStatus.InProgress, canConfirmClose, canReopen, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Status.Should().Be(IncidentStatus.Open);
        incident.DomainEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Incident_TransitionTo_RestrictedProfile_CannotResolve_ReturnsInvalidTransition(bool canConfirmClose, bool canReopen)
    {
        var incident = NewIncidentIn(IncidentStatus.InProgressValue);

        var result = incident.TransitionTo(IncidentStatus.Resolved, canConfirmClose, canReopen, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Status.Should().Be(IncidentStatus.InProgress);
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_TransitionTo_RestrictedProfile_WithoutItsFlag_ReturnsInvalidTransition()
    {
        // Fail-closed del perfil: Resolved→Closed exige canConfirmClose; con solo canReopen no se concede.
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.TransitionTo(IncidentStatus.Closed, canConfirmClose: false, canReopen: true, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Status.Should().Be(IncidentStatus.Resolved);
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_TransitionTo_FromClosed_RestrictedProfile_CannotReopen_ReturnsInvalidTransition()
    {
        // D5: Closed terminal — el Reporter tampoco reabre un cerrado (solo desde Resolved).
        var incident = NewIncidentIn(IncidentStatus.ClosedValue);

        var result = incident.TransitionTo(IncidentStatus.Open, canConfirmClose: false, canReopen: true, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Status.Should().Be(IncidentStatus.Closed);
        incident.DomainEvents.Should().BeEmpty();
    }

    // ==================================================================== US-2: Asignación (D7)

    [Fact]
    public void Incident_Assign_OnOpen_SetsAssigneeAndEmitsExactEvent()
    {
        var incident = NewOpenIncident();

        var result = incident.Assign(Agent, Reporter, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.AssignedTo.Should().Be(Agent);
        incident.AssignedAt.Should().Be(Clock.UtcNow);
        incident.UpdatedAt.Should().Be(Clock.UtcNow);
        incident.Status.Should().Be(IncidentStatus.Open); // la asignación NO cambia el estado

        var assigned = incident.DomainEvents.OfType<IncidentAssigned>().Should().ContainSingle().Subject;
        assigned.IncidentId.Should().Be(incident.Id);
        assigned.OrganizationId.Should().Be(Organization);
        assigned.ActorId.Should().Be(Reporter); // quien asigna
        assigned.AssigneeId.Should().Be(Agent);
        assigned.OccurredAt.Should().Be(Clock.UtcNow);
        incident.DomainEvents.Should().HaveCount(1);
    }

    [Fact]
    public void Incident_Assign_OnInProgress_DoesNotChangeStatus()
    {
        // La asignación es posible sobre Open/InProgress (T1): no interfiere con la transición.
        var incident = NewIncidentIn(IncidentStatus.InProgressValue);

        var result = incident.Assign(Agent, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.AssignedTo.Should().Be(Agent);
        incident.Status.Should().Be(IncidentStatus.InProgress);
        incident.DomainEvents.OfType<IncidentAssigned>().Should().ContainSingle();
    }

    [Fact]
    public void Incident_Assign_SelfAssignment_IsAllowed()
    {
        // D7: self-assignment permitido (un Agent puede asignarse a sí mismo).
        var incident = NewOpenIncident();

        var result = incident.Assign(Agent, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.AssignedTo.Should().Be(Agent);
    }

    [Fact]
    public void Incident_Assign_WhenAlreadyAssignedOnOpen_ReturnsAlreadyAssigned()
    {
        var incident = NewOpenIncident();
        incident.Assign(Agent, Reporter, Clock).IsSuccess.Should().BeTrue();
        incident.ClearDomainEvents();

        var result = incident.Assign(ActorId.From(Guid.NewGuid()), Agent, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AlreadyAssigned");
        incident.AssignedTo.Should().Be(Agent); // sin reasignación (D7)
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_Assign_WhenAlreadyAssignedOnInProgress_ReturnsAlreadyAssigned()
    {
        var incident = NewIncidentIn(IncidentStatus.InProgressValue);
        incident.Assign(Agent, Agent, Clock).IsSuccess.Should().BeTrue();
        incident.ClearDomainEvents();

        var result = incident.Assign(ActorId.From(Guid.NewGuid()), Agent, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.AlreadyAssigned");
        incident.AssignedTo.Should().Be(Agent);
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_Assign_WithEmptyGuid_ReturnsInvalidAssignee()
    {
        // Fail-closed de forma: el Guid vacío no es un asignado válido (la validez como
        // miembro Agent/Admin activo del tenant la resuelve Application con su puerto).
        var incident = NewOpenIncident();

        var result = incident.Assign(ActorId.From(Guid.Empty), Agent, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidAssignee");
        incident.AssignedTo.Should().BeNull();
        incident.DomainEvents.Should().BeEmpty();
    }

    // ============================================================ US-3: Comentarios (D8/D9)

    [Fact]
    public void Incident_AddComment_PublicOnOpen_AddsChildViaRootAndEmitsExactEvent()
    {
        var incident = NewOpenIncident();

        var result = incident.AddComment(Reporter, "  ¿Pueden revisar la **captura**?  ", isInternal: false, Clock);

        result.IsSuccess.Should().BeTrue();
        var comment = result.Value;
        comment.Id.Value.Should().NotBeEmpty();
        comment.AuthorId.Should().Be(Reporter);
        comment.Body.Value.Should().Be("¿Pueden revisar la **captura**?"); // trim (Markdown almacenado)
        comment.IsInternal.Should().BeFalse();
        comment.CreatedAt.Should().Be(Clock.UtcNow);

        incident.Comments.Should().ContainSingle().Which.Should().Be(comment); // hija visible solo por la raíz

        var commented = incident.DomainEvents.OfType<IncidentCommented>().Should().ContainSingle().Subject;
        commented.IncidentId.Should().Be(incident.Id);
        commented.OrganizationId.Should().Be(Organization);
        commented.CommentId.Should().Be(comment.Id);
        commented.AuthorId.Should().Be(Reporter);
        commented.IsInternal.Should().BeFalse();
        commented.OccurredAt.Should().Be(Clock.UtcNow);
        incident.DomainEvents.Should().HaveCount(1); // sin el cuerpo del comentario (sin PII, §10)
    }

    [Fact]
    public void Incident_AddComment_Internal_MarksIsInternalInEntityAndEvent()
    {
        // D9: que el autor pueda marcar interno lo autoriza Application (permiso
        // Incident:CommentInternal); Domain solo registra la marca.
        var incident = NewOpenIncident();

        var result = incident.AddComment(Agent, "Nota interna del equipo", isInternal: true, Clock);

        result.IsSuccess.Should().BeTrue();
        result.Value.IsInternal.Should().BeTrue();
        incident.Comments.Should().ContainSingle().Which.IsInternal.Should().BeTrue();

        var commented = incident.DomainEvents.OfType<IncidentCommented>().Should().ContainSingle().Subject;
        commented.IsInternal.Should().BeTrue();
    }

    [Fact]
    public void Incident_AddComment_OnResolved_IsAllowed()
    {
        // D8: solo se bloquea en Closed; en Open/InProgress/Resolved sí se comenta.
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.AddComment(Reporter, "Gracias por la resolución", isInternal: false, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Comments.Should().ContainSingle();
    }

    [Fact]
    public void Incident_AddComment_OnClosed_ReturnsInvalidTransitionWithoutSideEffects()
    {
        // D8: comentarios bloqueados en Closed — mismo código que la máquina (historial congelado).
        var incident = NewIncidentIn(IncidentStatus.ClosedValue);

        var result = incident.AddComment(Reporter, "Tarde", isInternal: false, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Comments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_AddComment_WithEmptyBody_PropagatesVoError()
    {
        var incident = NewOpenIncident();

        var result = incident.AddComment(Reporter, "   ", isInternal: false, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.Empty");
        incident.Comments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_AddComment_WithTooLongBody_PropagatesVoError()
    {
        var incident = NewOpenIncident();

        var result = incident.AddComment(Reporter, new string('a', CommentBody.MaxLength + 1), isInternal: false, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CommentBody.TooLong");
        incident.Comments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_Comments_AreExposedReadOnlyAndGrowOnlyViaRoot()
    {
        var incident = NewOpenIncident();

        incident.Comments.Should().BeAssignableTo<IReadOnlyCollection<IncidentComment>>();

        incident.AddComment(Reporter, "Primero", isInternal: false, Clock).IsSuccess.Should().BeTrue();
        incident.AddComment(Agent, "Segundo, interno", isInternal: true, Clock).IsSuccess.Should().BeTrue();

        incident.Comments.Should().HaveCount(2);
        incident.Comments.Select(c => c.IsInternal).Should().ContainInOrder(false, true);
    }
}
