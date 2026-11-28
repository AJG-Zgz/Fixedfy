using System.Net;
using System.Text.Json;
using Fixedfy.Api.Health;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Endpoints;

/// <summary>
/// Caso "Todo operativo" de la spec delta <c>api-foundation</c> (tarea 2.1).
/// </summary>
/// <remarks>
/// REQUIERE DOCKER: necesita un PostgreSQL real alcanzable. Queda excluido de la ejecución local por
/// defecto con <c>--filter "Requires!=docker"</c>. En CI (tarea 9.1) se habilita con un service
/// container de Postgres exportando <c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c>.
/// No se Testcontainers: su dependencia transitiva SSH.NET 2023.0.0 está marcada NU1903 (High) y su
/// parche (2026.0.0) no es binariamente compatible con Testcontainers 3.x.
/// Se comprueba únicamente que el check de base de datos pasa: spec 001 (P1) no define tablas.
/// </remarks>
public sealed class HealthReadyWithDatabaseTests
{
    internal const string ConnectionStringVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";

    [Fact]
    [Trait("Requires", "docker")]
    public async Task HealthReady_DbAndStorageUp_Returns200WithChecks()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Prueba pendiente: requiere un PostgreSQL alcanzable y {ConnectionStringVariable} definida " +
                "(service container de CI, tarea 9.1). Excluir con --filter \"Requires!=docker\".");
        }

        using var factory = new FixedfyApiFactory(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Postgres",
            ["ConnectionStrings:Database"] = connectionString,
        });

        var response = await factory.CreateClient().GetAsync(HealthSetup.ReadyPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HealthContractResponseWriter.ContentType, response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        Assert.Equal("healthy", document.RootElement.GetProperty("status").GetString());

        var checks = document.RootElement.GetProperty("checks");
        Assert.Equal("healthy", checks.GetProperty(DatabaseHealthCheck.CheckName).GetString());
        Assert.Equal("healthy", checks.GetProperty(StorageHealthCheck.CheckName).GetString());
    }
}
