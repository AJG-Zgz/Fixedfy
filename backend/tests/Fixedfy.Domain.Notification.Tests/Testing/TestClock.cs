using Fixedfy.Domain.Abstractions;

namespace Fixedfy.Domain.Notification.Tests;

/// <summary>
/// Reloj fijo para tests de dominio (réplica del <c>TestClock</c> de Domain.Ticketing.Tests).
/// </summary>
internal sealed class TestClock : IDateTimeProvider
{
    public DateTimeOffset UtcNow { get; }

    public TestClock(DateTimeOffset now) => UtcNow = now;

    public static TestClock Default { get; } = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
}
