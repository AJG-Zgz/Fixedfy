using System.Net;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Security;

/// <summary>
/// Tarea 8.4 (CO-009): fuera de sandbox la clave RSA de firma/validación se resuelve EN EL
/// ARRANQUE. Un host Production sin <c>Jwt:SigningKeyPem</c> no levanta (fail-fast), en lugar de
/// degradar hasta la primera petición autenticada. Con PEM, el arranque es normal.
/// </summary>
public sealed class JwtSigningKeyStartupTests
{
    [Fact]
    public void Host_ProductionWithoutSigningKey_FailsStartup()
    {
        // null en la última fuente de configuración gana sobre el PEM por defecto de la factoría.
        var overrides = new Dictionary<string, string?> { ["Jwt:SigningKeyPem"] = null };

        using var factory = new FixedfyApiFactory(
            overrides,
            environment: FixedfyApiFactory.ProductionEnvironment);

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Host_ProductionWithSigningKeyPem_StartsAndServes()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.ProductionEnvironment);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
