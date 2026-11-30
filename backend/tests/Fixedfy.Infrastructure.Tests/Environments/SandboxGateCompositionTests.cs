using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fixedfy.Infrastructure.Tests.Environments;

/// <summary>
/// Remediación BE-03/BE-04 (auditoría 10.2) — los dos gates de composición (Sqlite y billing Mock)
/// pasan de semánticas distintas a la ALLOWLIST ÚNICA { Development, Test }:
/// <list type="bullet">
/// <item>BE-03: Sqlite era DENYLIST (<c>!Production</c> ⇒ Staging y desconocidos lo admitían);
/// ahora exige entorno sandbox explícito (fail-closed), con el nombre autoritativo ya
/// threadado (parámetro <c>environmentName</c> → config → env vars).</item>
/// <item>BE-04: el proveedor billing <c>Mock</c> no tenía gate de entorno; ahora se rechaza fuera
/// del sandbox al RESOLVER <see cref="IQuotaGuard"/> (diferido, como el resto de la config).
/// Manual/Stripe (spec 002) quedan sin este gate: serían proveedores reales.</item>
/// </list>
/// Sin BD real: solo composición DI (los providers Postgres/Sqlite nunca se conectan).
/// </summary>
public sealed class SandboxGateCompositionTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    public void Sqlite_SandboxEnvironments_AreAllowed(string environmentName)
    {
        using var provider = BuildInfrastructure(env: environmentName, databaseProvider: "Sqlite");
        using var scope = provider.CreateScope();

        var context = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        Assert.Equal("Microsoft.EntityFrameworkCore.Sqlite", context.Database.ProviderName);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Bogus")]
    [InlineData("")]
    public void Sqlite_NonSandboxEnvironments_AreRejected(string environmentName)
    {
        using var provider = BuildInfrastructure(env: environmentName, databaseProvider: "Sqlite");
        using var scope = provider.CreateScope();

        // Acción de opciones diferida: el fallo emerge al resolver el DbContext.
        var thrown = Assert.ThrowsAny<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<FixedfyDbContext>());

        Exception root = thrown;
        while (root.InnerException is not null)
        {
            root = root.InnerException;
        }

        Assert.Contains("Sqlite", root.Message, StringComparison.Ordinal);
        Assert.Contains("Production", root.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    public void MockBilling_SandboxEnvironments_AreAllowed(string environmentName)
    {
        using var provider = BuildInfrastructure(
            env: environmentName,
            databaseProvider: "Postgres",
            billing:
            [
                ("Billing:Enabled", "true"),
                ("Billing:Provider", "Mock"),
            ]);

        var guard = provider.GetRequiredService<IQuotaGuard>();

        Assert.IsType<Fixedfy.Infrastructure.Billing.MockBillingProvider>(guard);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("")]
    public void MockBilling_NonSandboxEnvironments_AreRejectedOnResolve(string environmentName)
    {
        using var provider = BuildInfrastructure(
            env: environmentName,
            databaseProvider: "Postgres",
            billing:
            [
                ("Billing:Enabled", "true"),
                ("Billing:Provider", "Mock"),
            ]);

        var thrown = Assert.ThrowsAny<InvalidOperationException>(
            () => provider.GetRequiredService<IQuotaGuard>());

        Exception root = thrown;
        while (root.InnerException is not null)
        {
            root = root.InnerException;
        }

        Assert.Contains("Mock", root.Message, StringComparison.Ordinal);
    }

    /// <summary>El NoOp (Billing desactivado) no sufre gate: debe funcionar en cualquier entorno.</summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void DisabledBilling_IsAllowedInAnyEnvironment(string environmentName)
    {
        using var provider = BuildInfrastructure(env: environmentName, databaseProvider: "Postgres");

        Assert.IsType<Fixedfy.Infrastructure.Billing.NoOpQuotaGuard>(provider.GetRequiredService<IQuotaGuard>());
    }

    private static ServiceProvider BuildInfrastructure(
        string env,
        string databaseProvider,
        params (string Key, string Value)[] billing)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = databaseProvider,
            ["ConnectionStrings:Database"] = databaseProvider == "Sqlite"
                ? "Data Source=:memory:"
                : "Host=localhost;Database=fixedfy_sandbox_gate_tests",
            ["Storage:Provider"] = "Local",
        };

        foreach (var (key, value) in billing)
        {
            settings[key] = value;
        }

        var services = new ServiceCollection();
        services.AddFixedfyInfrastructure(new InMemoryConfiguration(settings), environmentName: env);
        return services.BuildServiceProvider();
    }
}
