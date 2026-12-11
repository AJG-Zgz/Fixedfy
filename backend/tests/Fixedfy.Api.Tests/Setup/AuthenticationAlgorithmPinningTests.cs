using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Fixedfy.Api.Tests.Setup;

/// <summary>
/// BK-A03 (AUD-01): pinning de algoritmos en los <c>TokenValidationParameters</c> del esquema
/// JWT Bearer REAL del host (<c>AddFixedfyAuthentication</c>). El token RS256 emitido por el
/// generador del producto (misma clave persistida) sigue validando; un token forjado con la
/// MISMA clave y OTRO algoritmo (PS256) queda rechazado. Sin el pinning, la firma válida con
/// la clave correcta habría bastado para aceptarlo.
/// </summary>
public sealed class AuthenticationAlgorithmPinningTests
{
    [Fact]
    public void BearerValidation_GeneratorRs256TokenValidates_AndDifferentAlgorithmTokenIsRejected()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fixedfy-api-tests", "alg-pinning-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var signingKeyPath = Path.Combine(directory, "signing.pem");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "Fixedfy",
            ["Jwt:Audience"] = "FixedfyApi",
            ["Jwt:KeyId"] = "alg-pinning-test",
            ["Jwt:SigningKeyPath"] = signingKeyPath,
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddFixedfyAuthentication(environmentName: "Development");
        using var provider = services.BuildServiceProvider();

        var bearerOptions = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);

        // El token legítimo del generador del producto (RS256, misma clave) se valida bien.
        var jwtOptions = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()!;
        using var generator = new JwtTokenGenerator(
            Options.Create(jwtOptions),
            Options.Create(new AuthOptions()),
            environmentName: "Development");
        var token = generator.GenerateAccessToken(
            UserId.Create(), Guid.NewGuid(), "acme", DateTimeOffset.UtcNow);

        var handler = new JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(token.Token, bearerOptions.TokenValidationParameters, out _);
        Assert.NotNull(principal);
        Assert.True(principal!.Identity?.IsAuthenticated);

        // Forjado con la MISMA clave y OTRO algoritmo (PS256): rechazado por el pinning.
        var forged = ForgeTokenWithDifferentAlgorithm(signingKeyPath);

        Assert.ThrowsAny<SecurityTokenException>(
            () => handler.ValidateToken(forged, bearerOptions.TokenValidationParameters, out _));
    }

    private static string ForgeTokenWithDifferentAlgorithm(string signingKeyPath)
    {
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(signingKeyPath));

        // Misma clave, mismo emisor/audiencia y misma vigencia: la ÚNICA diferencia es el
        // algoritmo (PS256) — el pinning es lo único que puede rechazarlo.
        var credentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSsaPssSha256);
        var now = DateTime.UtcNow;
        var header = new JwtHeader(credentials);
        var payload = new JwtPayload(
            "Fixedfy",
            "FixedfyApi",
            [new Claim("sub", Guid.NewGuid().ToString()), new Claim("tenant_id", Guid.NewGuid().ToString())],
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(15),
            issuedAt: now);

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(header, payload));
    }
}
