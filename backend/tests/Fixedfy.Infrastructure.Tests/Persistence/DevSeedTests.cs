using Fixedfy.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 4.5 (rojo) — delta <c>data-platform</c> "Sin credenciales de producción en seed" y
/// AGENTS.md §8: el seed es SOLO Development/Test (<c>test-tenant</c>, <c>admin@fixedfy.test</c>),
/// jamás en Staging/Production ni entornos desconocidos. Decisión P1: en spec 001 no hay tablas ni
/// migraciones, así que el entregable honesto es el GATE de entorno + los identificadores exactos
/// con un runner controlado; la materialización real llega con spec 003 (punto de extensión).
/// </summary>
public sealed class DevSeedTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("development")]
    [InlineData("  Development  ")]
    [InlineData("Test")]
    [InlineData("test")]
    public void DevSeedGate_DevelopmentOrTest_IsEnabled(string environmentName)
        => Assert.True(DevSeedGate.IsSeedEnvironment(environmentName));

    [Theory]
    [InlineData("Production")]
    [InlineData("production")]
    [InlineData("Staging")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Desconocido")]
    public void DevSeedGate_ProductionStagingOrUnknown_IsDisabled(string? environmentName)
        => Assert.False(DevSeedGate.IsSeedEnvironment(environmentName));

    [Fact]
    public void DevSeedData_Identifiers_MatchDocumentedDevOnlyValues()
    {
        // AGENTS §8: los identificadores literales son el contrato del seed de desarrollo.
        Assert.Equal("test-tenant", DevSeedData.TenantSlug);
        Assert.Equal("admin@fixedfy.test", DevSeedData.AdminEmail);

        // El dominio .test garantiza que no puede ser una cuenta real; la contraseña es la
        // documentación pública de dev (Admin123!), no un secreto.
        Assert.EndsWith("@fixedfy.test", DevSeedData.AdminEmail, StringComparison.Ordinal);
        Assert.Equal("Admin123!", DevSeedData.AdminPasswordDevelopmentOnly);
    }

    /// <summary>Doble defensa: aunque alguien instancie el runner fuera del gate, no ejecuta.</summary>
    [Fact]
    public void DevSeedRunner_ProductionEnvironment_StepNeverRuns()
    {
        var runner = new DevSeedRunner("Production", NullLogger<DevSeedRunner>.Instance);

        runner.Run();

        Assert.False(runner.SeedStepExecuted);
    }

    [Fact]
    public void DevSeedRunner_DevelopmentEnvironment_ExecutesControlledStep()
    {
        var runner = new DevSeedRunner("Development", NullLogger<DevSeedRunner>.Instance);

        runner.Run();

        Assert.True(runner.SeedStepExecuted);
    }
}
