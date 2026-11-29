using Fixedfy.Application.Ports;

namespace Fixedfy.Application.Tests.Clock;

/// <summary>
/// Spec delta <c>data-platform</c> — "Convenciones de datos definidas" / "Reloj determinista en
/// tests" (tarea 3.1). Application solo conoce el contrato <see cref="IDateTimeProvider"/>; el
/// reloj del sistema vive en Infrastructure y nunca se usa <c>DateTime.Now</c> dentro de las capas
/// internas (AGENTS.md §4).
/// </summary>
public sealed class DateTimeProviderTests
{
    private static readonly DateTimeOffset FrozenUtc = new(2026, 11, 29, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public void DateTimeProvider_FakeClock_ReturnsInjectedUtc()
    {
        IDateTimeProvider clock = new FrozenDateTimeProvider(FrozenUtc);

        var registered = clock.UtcNow;

        Assert.Equal(FrozenUtc, registered);
        Assert.Equal(TimeSpan.Zero, registered.Offset);

        // DateTimeOffset no expone Kind: la equivalencia a UTC se comprueba vía UtcDateTime.
        Assert.Equal(DateTimeKind.Utc, registered.UtcDateTime.Kind);
    }

    /// <summary>Fake local: demuestra que el contrato es sustituible sin tocar el producto.</summary>
    private sealed class FrozenDateTimeProvider(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}
