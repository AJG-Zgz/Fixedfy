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

    /// <summary>
    /// BE-A-03 (AUD-01): la clave SOLO-DEV petrificada en el repo está en DENY-LIST fuera de
    /// sandbox. Un host Production configurado con <c>Identity__TwoFactor__EncryptionKey</c> =
    /// clave de desarrollo del repo NO arranca (fail-fast de ValidateOnStart) con el mensaje
    /// accionable del validador — un error de operador no puede dejar la clave pública del repo
    /// protegiendo los secretos TOTP de producción.
    /// </summary>
    [Fact]
    public void Host_ProductionWithRepositoryDevelopmentKey_FailsStartup()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Identity:TwoFactor:EncryptionKey"] = FixedfyApiFactory.DevelopmentEncryptionKey,
        };

        using var factory = new FixedfyApiFactory(
            overrides,
            environment: FixedfyApiFactory.ProductionEnvironment);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "no es válida fuera de sandbox",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>BE-A-03: el positivo — un host Production con una clave PROPIA (no la del repo)
    /// arranca y sirve, de modo que la deny-list no bloquea despliegues legítimos.</summary>
    [Fact]
    public async Task Host_ProductionWithSigningKeyPem_StartsAndServes()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.ProductionEnvironment);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
