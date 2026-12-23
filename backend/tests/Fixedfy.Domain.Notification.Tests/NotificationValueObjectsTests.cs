using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Notification.Tests;

/// <summary>
/// VOs del contexto Notification (spec 009 §5): igualdad por componente, conversiones y
/// generación de ids (patrón de los tests de VOs de Ticketing).
/// </summary>
public class NotificationValueObjectsTests
{
    [Fact]
    public void Create_GeneratesNewGuidEachCall()
    {
        var first = NotificationId.Create();
        var second = NotificationId.Create();

        first.Value.Should().NotBe(Guid.Empty);
        second.Value.Should().NotBe(Guid.Empty);
        first.Should().NotBe(second);
    }

    [Fact]
    public void NotificationId_FromRoundTrip_PreservesValue()
    {
        var value = Guid.Parse("33333333-3333-3333-3333-333333333333");

        NotificationId.From(value).Value.Should().Be(value);
    }

    [Fact]
    public void OrganizationId_Equality_ByComponentValue()
    {
        var value = Guid.Parse("11111111-1111-1111-1111-111111111111");

        OrganizationId.From(value).Should().Be(OrganizationId.From(value));
        OrganizationId.From(value).Should().NotBe(OrganizationId.From(Guid.NewGuid()));
        ((Guid)OrganizationId.From(value)).Should().Be(value); // conversión implícita
    }

    [Fact]
    public void UserId_Equality_ByComponentValue()
    {
        var value = Guid.Parse("44444444-4444-4444-4444-444444444444");

        UserId.From(value).Should().Be(UserId.From(value));
        UserId.From(value).Should().NotBe(UserId.From(Guid.NewGuid()));
        ((Guid)UserId.From(value)).Should().Be(value); // conversión implícita
    }

    [Fact]
    public void Ids_FromDifferentVoTypes_WithSameGuid_AreNotEqual()
    {
        // Tipos distintos → jamás iguales aunque el Guid coincida (sin confusión de ids).
        var value = Guid.Parse("55555555-5555-5555-5555-555555555555");

        NotificationId.From(value).Should().NotBe(UserId.From(value));
        NotificationId.From(value).Should().NotBe(OrganizationId.From(value));
    }
}
