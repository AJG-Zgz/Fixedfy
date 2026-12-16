using Fixedfy.Domain.Abstractions;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Reloj fijo para tests de dominio (réplica del <c>TestClock</c> de Domain.Identity.Tests).
/// </summary>
internal sealed class TestClock : IDateTimeProvider
{
    public DateTimeOffset UtcNow { get; }

    public TestClock(DateTimeOffset now) => UtcNow = now;

    public static TestClock Default { get; } = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
}
