using System.Net;
using System.Text.Json;
using Fixedfy.Api.Health;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fixedfy.Api.Tests.Endpoints;

/// <summary>
/// Spec delta <c>api-foundation</c> — liveness sin dependencias y readiness con checks de base de
/// datos y almacenamiento, degradado 503 sin exponer información interna (tareas 2.1 y 2.3).
/// </summary>
public sealed class HealthEndpointTests
{
    [Fact]
    public async Task HealthLive_NoDependencies_Returns200()
    {
        // La BD está caída y aun así liveness responde: el check no toca dependencias.
        using var factory = new FixedfyApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = FixedfyApiFactory.UnreachableDatabaseConnectionString,
        });

        var response = await factory.CreateClient().GetAsync(HealthSetup.LivePath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HealthContractResponseWriter.ContentType, response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("healthy", document.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task HealthReady_StorageUpDatabaseDown_Returns503Degraded()
    {
        using var factory = new FixedfyApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = FixedfyApiFactory.UnreachableDatabaseConnectionString,
        });

        var response = await factory.CreateClient().GetAsync(HealthSetup.ReadyPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(HealthContractResponseWriter.ContentType, response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());

        var checks = document.RootElement.GetProperty("checks");
        Assert.Equal("degraded", checks.GetProperty(DatabaseHealthCheck.CheckName).GetString());
        Assert.Equal("healthy", checks.GetProperty(StorageHealthCheck.CheckName).GetString());

        // OWASP: readiness anónimo no puede filtrar stack, cadena de conexión ni rutas locales.
        Assert.DoesNotContain("at Fixedfy", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Npgsql", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", body, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.StorageRoot, body, StringComparison.Ordinal);
        Assert.False(checks.TryGetProperty("data", out _));
        Assert.False(checks.TryGetProperty("description", out _));
    }

    [Fact]
    public async Task HealthContract_UnhealthyMapsToDegradedWord()
    {
        // El contrato de spec 001 solo tiene dos palabras; Unhealthy colapsa en "degraded".
        Assert.Equal("healthy", HealthContractResponseWriter.ToContractStatus(HealthStatus.Healthy));
        Assert.Equal("degraded", HealthContractResponseWriter.ToContractStatus(HealthStatus.Degraded));
        Assert.Equal("degraded", HealthContractResponseWriter.ToContractStatus(HealthStatus.Unhealthy));
    }
}
