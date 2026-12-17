using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>IncidentStatus</c> (spec 006 §3 + 007 D1/D5): cuatro estados singleton
/// (<c>Open</c>, <c>InProgress</c>, <c>Resolved</c>, <c>Closed</c>) y la máquina de estados
/// cerrada <c>CanTransitionTo</c> (fail-closed).
/// </summary>
public class IncidentStatusTests
{
    /// <summary>Resolución de estados por su valor persistible para las teorías de la matriz.</summary>
    private static IncidentStatus Parse(string value) => value switch
    {
        IncidentStatus.OpenValue => IncidentStatus.Open,
        IncidentStatus.InProgressValue => IncidentStatus.InProgress,
        IncidentStatus.ResolvedValue => IncidentStatus.Resolved,
        IncidentStatus.ClosedValue => IncidentStatus.Closed,
        _ => throw new InvalidOperationException("Estado no soportado por el test"),
    };

    [Fact]
    public void IncidentStatus_Open_ExposesSinglePersistenceValue()
    {
        IncidentStatus.Open.Value.Should().Be("Open");
    }

    [Fact]
    public void IncidentStatus_Open_IsSingletonAndEqualByValue()
    {
        IncidentStatus.Open.Should().BeSameAs(IncidentStatus.Open);
        IncidentStatus.Open.Should().Be(IncidentStatus.Open);
    }

    [Fact]
    public void IncidentStatus_ToString_ReturnsPersistenceValue()
    {
        IncidentStatus.Open.ToString().Should().Be("Open");
    }

    // ------------------------------------------------------- Estados nuevos (007, D1/D5)

    [Fact]
    public void IncidentStatus_NewStates_ExposePersistenceValues()
    {
        IncidentStatus.InProgress.Value.Should().Be("InProgress");
        IncidentStatus.Resolved.Value.Should().Be("Resolved");
        IncidentStatus.Closed.Value.Should().Be("Closed");
    }

    [Fact]
    public void IncidentStatus_NewStates_AreSingletonsAndEqualByValue()
    {
        IncidentStatus.InProgress.Should().BeSameAs(IncidentStatus.InProgress);
        IncidentStatus.Resolved.Should().BeSameAs(IncidentStatus.Resolved);
        IncidentStatus.Closed.Should().BeSameAs(IncidentStatus.Closed);

        IncidentStatus.InProgress.Should().Be(IncidentStatus.InProgress);
        IncidentStatus.Closed.Should().NotBe(IncidentStatus.Resolved);
    }

    // ------------------------------------------------------------- Máquina D5 (CanTransitionTo)

    [Theory]
    [InlineData("Open", "InProgress")]
    [InlineData("InProgress", "Resolved")]
    [InlineData("Resolved", "Closed")]
    [InlineData("Resolved", "Open")] // reapertura (D1)
    public void IncidentStatus_CanTransitionTo_WithDeclaredEdge_ReturnsTrue(string from, string to)
    {
        Parse(from).CanTransitionTo(Parse(to)).Should().BeTrue();
    }

    [Theory]
    [InlineData("Open", "Resolved")]
    [InlineData("Open", "Closed")]
    [InlineData("Open", "Open")]
    [InlineData("InProgress", "Open")]   // vuelta atrás NO permitida en MVP (D5)
    [InlineData("InProgress", "Closed")]
    [InlineData("InProgress", "InProgress")]
    [InlineData("Resolved", "InProgress")]
    [InlineData("Resolved", "Resolved")]
    [InlineData("Closed", "Open")]       // Closed es terminal (D5)
    [InlineData("Closed", "InProgress")]
    [InlineData("Closed", "Resolved")]
    [InlineData("Closed", "Closed")]
    public void IncidentStatus_CanTransitionTo_WithUndeclaredEdge_ReturnsFalse(string from, string to)
    {
        Parse(from).CanTransitionTo(Parse(to)).Should().BeFalse();
    }

    [Fact]
    public void IncidentStatus_CanTransitionTo_WithNullTarget_FailsClosed()
    {
        IncidentStatus.Open.CanTransitionTo(null).Should().BeFalse();
        IncidentStatus.Closed.CanTransitionTo(null).Should().BeFalse();
    }

    // Nota: el caso "estado desconocido" es inalcanzable desde el proyecto de tests — el VO
    // es sealed con constructor privado y no expone Create(string), de modo que fuera del
    // ensamblado solo existen los cuatro singletons. La rama por defecto de CanTransitionTo
    // (fail-closed ante combinación no declarada) queda cubierta por la teoría de aristas
    // inválidas, que ejercita el mismo switch.
}
