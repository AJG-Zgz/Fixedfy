using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Infrastructure.Environments;
using Xunit;

namespace Fixedfy.Api.Tests.Security;

/// <summary>
/// Remediación BE-02/03/04 (auditoría 10.2) — allowlist ÚNICA de entornos sandbox. Un solo
/// predicado compartido (<see cref="SandboxEnvironments.IsSandbox"/>) para seam de pruebas,
/// Sqlite, seed y billing Mock: { Development, Test } explícitos; nulo/desconocido/Staging/
/// Production ⇒ NO sandbox (fail-closed). Aquí se fija el contrato del seam sobre el host REAL.
/// </summary>
public sealed class SandboxEnvironmentGateTests
{
    /// <summary>Perro de la allowlist compartida: mismos nombres que consumen los gates.</summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("development", true)]
    [InlineData("  Development  ", true)]
    [InlineData("Test", true)]
    [InlineData("TEST", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("Bogus", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void SandboxEnvironments_OnlyDevelopmentAndTest(string? environmentName, bool expected)
        => Assert.Equal(expected, SandboxEnvironments.IsSandbox(environmentName));

    /// <summary>
    /// BE-02: el seam <c>/__test-only</c> queda ligado a la allowlist sandbox (antes era denylist
    /// <c>!IsProduction</c>: Staging y nombres desconocidos seguían exponiendo el seam). Con la
    /// bandera <c>Testing:FaultEndpoint=true</c> puesta, solo Development/Test lo mapean.
    /// </summary>
    [Theory]
    [InlineData(FixedfyApiFactory.DevelopmentEnvironment, true)]
    [InlineData("Test", true)]
    [InlineData(FixedfyApiFactory.ProductionEnvironment, false)]
    [InlineData("Staging", false)]
    public async Task TestSeam_SandboxAllowlist_OnlyMappedInDevelopmentAndTest(string environment, bool mapped)
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true, environment: environment);

        var response = await factory.CreateClient().GetAsync($"{TestFaultPaths.StatusPath}/403");

        Assert.Equal(mapped ? 403 : 404, (int)response.StatusCode);
    }
}
