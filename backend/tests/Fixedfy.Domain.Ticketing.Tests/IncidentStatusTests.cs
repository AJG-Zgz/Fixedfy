using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>IncidentStatus</c> (spec 006, §3, D5): un único valor <c>Open</c> en 006,
/// singleton por diseño; 007 añadirá los estados de transición como nuevas instancias
/// estáticas con el mismo constructor privado.
/// </summary>
public class IncidentStatusTests
{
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
}
