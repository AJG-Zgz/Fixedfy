using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests de la raíz <c>Incident</c> (spec 006, T1, US-1 en Domain): creación en estado
/// <c>Open</c> con evento exacto único, invariantes de forma de los VOs y ausencia de
/// mutaciones de estado (006 = solo creación; transiciones en 007).
/// </summary>
public class IncidentTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly OrganizationId Organization = OrganizationId.From(Guid.NewGuid());
    private static readonly CategoryId Category = CategoryId.From(Guid.NewGuid());
    private static readonly PriorityId Priority = PriorityId.From(Guid.NewGuid());
    private static readonly ActorId Actor = ActorId.From(Guid.NewGuid());

    private static Result<Incident> CreateValid(
        string reference = "INC-000001",
        string title = "Impresora atascada",
        string description = "## Pasos\n1. Encender\n2. Reiniciar")
        => Incident.Create(Organization, reference, title, description, Category, Priority, Actor, Clock);

    // ------------------------------------------------------------------ Create (válido)

    [Fact]
    public void Incident_Create_WithValidInput_CreatesOpenIncidentWithAllFields()
    {
        var result = CreateValid();

        result.IsSuccess.Should().BeTrue();
        var incident = result.Value;
        incident.Id.Value.Should().NotBeEmpty();
        incident.OrganizationId.Should().Be(Organization);
        incident.Reference.Value.Should().Be("INC-000001");
        incident.Title.Value.Should().Be("Impresora atascada");
        incident.DescriptionMarkdown.Value.Should().Be("## Pasos\n1. Encender\n2. Reiniciar");
        incident.CategoryId.Should().Be(Category);
        incident.PriorityId.Should().Be(Priority);
        incident.Status.Should().Be(IncidentStatus.Open);
        incident.CreatedBy.Should().Be(Actor);
        incident.CreatedAt.Should().Be(Clock.UtcNow);
        incident.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void Incident_Create_WithSpacesInTitle_TrimsTitle()
    {
        var result = Incident.Create(Organization, "INC-000001", "  Impresora atascada  ", "Descripción", Category, Priority, Actor, Clock);

        result.Value.Title.Value.Should().Be("Impresora atascada");
    }

    [Fact]
    public void Incident_Create_AlwaysStartsOpen_RegardlessOfInput()
    {
        // Regla 1: el estado inicial de toda incidencia es Open (D5); no hay estado de entrada.
        var result = CreateValid();

        result.Value.Status.Value.Should().Be("Open");
    }

    // ------------------------------------------------------------------ Evento exacto

    [Fact]
    public void Incident_Create_EmitsExactlyOneIncidentCreatedWithFullPayload()
    {
        var result = CreateValid();

        var created = result.Value.DomainEvents.OfType<IncidentCreated>().Should().ContainSingle().Subject;
        created.IncidentId.Should().Be(result.Value.Id);
        created.OrganizationId.Should().Be(Organization);
        created.Reference.Should().Be(result.Value.Reference);
        created.Title.Should().Be(result.Value.Title);
        created.CategoryId.Should().Be(Category);
        created.PriorityId.Should().Be(Priority);
        created.ActorId.Should().Be(Actor);
        created.OccurredAt.Should().Be(Clock.UtcNow);
        result.Value.DomainEvents.Should().HaveCount(1); // exactamente los esperados por la operación
    }

    // ------------------------------------------------------------------ Create (inválido)

    [Fact]
    public void Incident_Create_WithEmptyTitle_ReturnsInvalidTitle()
    {
        var result = CreateValid(title: "   ");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTitle");
    }

    [Fact]
    public void Incident_Create_WithTooLongTitle_ReturnsInvalidTitle()
    {
        var result = CreateValid(title: new string('a', IncidentTitle.MaxLength + 1));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTitle");
    }

    [Fact]
    public void Incident_Create_WithEmptyDescription_ReturnsInvalidDescription()
    {
        var result = CreateValid(description: "");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidDescription");
    }

    [Fact]
    public void Incident_Create_WithTooLongDescription_ReturnsInvalidDescription()
    {
        var result = CreateValid(description: new string('a', IncidentDescription.MaxLength + 1));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidDescription");
    }

    [Theory]
    [InlineData("inc-5")]
    [InlineData("INC-")]
    [InlineData("INC-ABC123")]
    [InlineData("INC-12345")]
    public void Incident_Create_WithMalformedReference_ReturnsInvalidReference(string reference)
    {
        var result = CreateValid(reference: reference);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidReference");
    }

    [Fact]
    public void Incident_Create_WithReferenceFromNext_AcceptsGeneratedForm()
    {
        // El contador es de Infrastructure (T3): Domain solo ve la referencia ya generada.
        // Se cubre que una referencia producida por Next pasa el invariante de forma del agregado.
        var reference = Reference.Next(0).Value;

        var result = CreateValid(reference: reference.Value);

        result.IsSuccess.Should().BeTrue();
        result.Value.Reference.Value.Should().Be("INC-000001");
    }
}
