using Fixedfy.Domain.Abstractions;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Reloj fijo para tests de dominio (misma función que el fake privado de <c>UserTests</c>,
/// compartido aquí para los tests de Organization/Membership).
/// </summary>
internal sealed class TestClock : IDateTimeProvider
{
    public DateTimeOffset UtcNow { get; }

    public TestClock(DateTimeOffset now) => UtcNow = now;

    public static TestClock Default { get; } = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
}
