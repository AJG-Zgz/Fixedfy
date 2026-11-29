using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Clock;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Composition;

/// <summary>
/// Tarea 3.2: el reloj UTC queda compuesto en la API. Ningún endpoint lo consume todavía
/// (llega con las specs 002+), pero el puerto de Application debe resolverse desde el host real
/// para que ningún handler futuro tenga que recurrir a <c>DateTime.Now</c> (AGENTS.md §4).
/// </summary>
public sealed class DateTimeProviderCompositionTests
{
    [Fact]
    public void DateTimeProvider_ApiHost_ResolvesSystemClockAsSingleton()
    {
        using var factory = new FixedfyApiFactory();

        var clock = factory.Services.GetRequiredService<IDateTimeProvider>();

        Assert.IsType<SystemDateTimeProvider>(clock);
        Assert.Same(clock, factory.Services.GetRequiredService<IDateTimeProvider>());
        Assert.Equal(TimeSpan.Zero, clock.UtcNow.Offset);
    }
}
