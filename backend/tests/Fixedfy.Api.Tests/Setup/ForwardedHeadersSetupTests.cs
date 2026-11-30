using System.Net;
using Fixedfy.Api.Setup;
using Microsoft.AspNetCore.Builder; // ForwardedHeadersOptions (el tipo vive aquí, no en HttpOverrides)
using Microsoft.AspNetCore.HttpOverrides; // ForwardedHeaders, IPNetwork
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fixedfy.Api.Tests.Setup;

/// <summary>
/// Remediación BE-05 (auditoría 10.2) — <c>ForwardedHeaders</c> con confianza EXPLÍCITA.
/// Antes: flag ON ⇒ KnownProxies/KnownNetworks vacíos = cualquier cliente forjaba
/// <c>X-Forwarded-Proto: https</c> (y con él el gate HSTS, el scheme y el IP de rate-limit
/// futuro). Ahora (fail-closed): el flag ON sin listas explícitas NO aplica la reescritura y
/// registra un warning claro; con listas, solo confía en esas IPs/CIDR. <c>IPNetwork</c> de
/// .NET 8 parsea CIDR nativamente (no hace falta inventarse pares base/máscara).
/// </summary>
public sealed class ForwardedHeadersSetupTests
{
    [Fact]
    public void BuildOptions_FlagAbsent_ReturnsNull()
        => Assert.Null(Build(new Dictionary<string, string?>()));

    [Fact]
    public void BuildOptions_FlagFalse_ReturnsNull()
        => Assert.Null(Build(new Dictionary<string, string?>
        {
            ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "false",
        }));

    [Fact]
    public void BuildOptions_FlagOnWithoutTrustList_ReturnsNullAndWarns()
    {
        var logger = new RecordingLogger();

        var options = Build(
            new Dictionary<string, string?> { ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true" },
            logger);

        // Fail-closed: sin lista de confianza NO se reescribe nada.
        Assert.Null(options);

        // Y queda un warning accionable en log (sin PII ni valores).
        Assert.Contains(logger.Warnings, message =>
            message.Contains("KnownProxies", StringComparison.Ordinal)
            || message.Contains("forwarded", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildOptions_FlagOnWithKnownProxies_TrustsOnlyThose()
    {
        var options = Build(new Dictionary<string, string?>
        {
            ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true",
            ["Security:Forwarded:KnownProxies:0"] = "127.0.0.1",
            ["Security:Forwarded:KnownProxies:1"] = "10.1.2.3",
        });

        Assert.NotNull(options);
        Assert.Equal(2, options!.KnownProxies.Count);
        // .NET 8: KnownProxies = IList<IPAddress>.
        Assert.Contains(options.KnownProxies, proxy => proxy.Equals(IPAddress.Loopback));
        Assert.Equal(
            ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            options.ForwardedHeaders);
    }

    [Fact]
    public void BuildOptions_FlagOnWithKnownNetworks_ParsesCidr()
    {
        var options = Build(new Dictionary<string, string?>
        {
            ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true",
            ["Security:Forwarded:KnownNetworks:0"] = "10.0.0.0/8",
        });

        Assert.NotNull(options);
        Assert.Single(options!.KnownNetworks);
    }

    [Fact]
    public void BuildOptions_InvalidProxyAddress_FailsLoud()
    {
        var failure = Record.Exception(() => Build(new Dictionary<string, string?>
        {
            ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true",
            ["Security:Forwarded:KnownProxies:0"] = "no-es-una-ip",
        }));

        var invalid = Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains("KnownProxies", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildOptions_InvalidCidr_FailsLoud()
    {
        var failure = Record.Exception(() => Build(new Dictionary<string, string?>
        {
            ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true",
            ["Security:Forwarded:KnownNetworks:0"] = "10.0.0.0/99",
        }));

        Assert.IsType<InvalidOperationException>(failure);
    }

    private static ForwardedHeadersOptions? Build(
        Dictionary<string, string?> settings,
        ILogger? logger = null)
        => ForwardedHeadersSetup.BuildOptions(
            new ConfigurationBuilder()
                .AddInMemoryCollection(settings)
                .Build(),
            logger);

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => throw new NotSupportedException();

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
