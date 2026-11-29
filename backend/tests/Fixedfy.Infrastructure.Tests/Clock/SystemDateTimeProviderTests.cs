using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Clock;

namespace Fixedfy.Infrastructure.Tests.Clock;

/// <summary>
/// Spec delta <c>data-platform</c> — "Convenciones de datos definidas" (tarea 3.1/3.2). El
/// proveedor real se prueba en Infrastructure.Tests porque es un tipo de Infrastructure:
/// Application.Tests no debe referenciar esta capa (AGENTS.md §2, dependencias hacia dentro).
/// </summary>
public sealed class SystemDateTimeProviderTests
{
    [Fact]
    public void DateTimeProvider_Default_ReturnsUtcNow()
    {
        IDateTimeProvider clock = new SystemDateTimeProvider();

        var before = DateTimeOffset.UtcNow;
        var now = clock.UtcNow;
        var after = DateTimeOffset.UtcNow;

        // UTC estricto: offset cero (DateTimeOffset no expone Kind, se comprueba vía UtcDateTime).
        Assert.Equal(TimeSpan.Zero, now.Offset);
        Assert.Equal(DateTimeKind.Utc, now.UtcDateTime.Kind);

        // Reloj real, no congelado: avanza con el del sistema.
        Assert.InRange(now, before, after);
    }
}
