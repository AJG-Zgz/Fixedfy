using System.Security.Cryptography;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Autenticación de la API con JWT Bearer (spec 002, tarea 3.2). Valida los access tokens RS256
/// emitidos por <see cref="JwtTokenGenerator"/> con la MISMA clave y los mismos parámetros
/// (issuer, audience, vigencia sin tolerancia), sin duplicar la generación/carga de la clave.
/// </summary>
/// <remarks>
/// <para>
/// La clave se carga con <see cref="RsaSigningKeyProvider"/>, el único punto que decide entre el
/// PEM configurado (Production/Key Vault) y la clave persistida en Development/Test. La carga es
/// PEREZOSA y ocurre al validar el primer token: así los hosts que no usan autenticación (health,
/// Swagger en Production, tests de composición) no exigen una clave que la plataforma spec 001
/// todavía no les entrega. Un token presentado sin clave válida falla en cerrado.
/// </para>
/// <para>
/// <c>MapInboundClaims = false</c> y <c>NameClaimType = "sub"</c> preservan los nombres de claim
/// del contrato (<c>sub</c>, <c>tenant_id</c>) tal como los emite el generador; el resto del
/// pipeline (<c>JwtTenantContext</c>, logout) los lee sin traducciones implícitas.
/// </para>
/// </remarks>
public static class AuthenticationSetup
{
    /// <summary>Claim de identidad conservado sin remapear a <see cref="System.Security.Claims.ClaimTypes"/>.</summary>
    public const string NameClaimType = "sub";

    /// <summary>
    /// Registra <c>AddAuthentication</c> con el esquema JWT Bearer y la validación RS256.
    /// </summary>
    /// <param name="services">Contenedor de servicios del host.</param>
    /// <param name="environmentName">
    /// Entorno autoritativo del host (mismo usado por el generador): decide si la clave puede
    /// generarse en archivo (Development/Test) o exige PEM (Production).
    /// </param>
    public static IServiceCollection AddFixedfyAuthentication(
        this IServiceCollection services,
        string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(sp => new JwtSigningKeyMaterial(
            sp.GetRequiredService<IConfiguration>(),
            environmentName));

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        // RequireAuthorization (logout) exige el servicio de autorización: sin él UseAuthorization
        // aborta el arranque del host (no solo la petición).
        services.AddAuthorization();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<JwtSigningKeyMaterial>((options, material) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = material.Options.Issuer,
                    ValidateAudience = true,
                    ValidAudience = material.Options.Audience,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.Zero,
                    ValidateIssuerSigningKey = true,
                    // Resolver perezoso: la clave RSA se carga solo al validar un token real.
                    IssuerSigningKeyResolver = (_, _, _, _) => material.ResolveSigningKeys(),
                    // BK-A03 (AUD-01): pinning de algoritmo — solo se acepta el RS256 que emite el
                    // propio generador (misma constante que sus SigningCredentials). Un token
                    // forjado con otra firma HS/PS/ES queda rechazado aunque la clave encaje.
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    NameClaimType = NameClaimType,
                };
            });

        return services;
    }

    /// <summary>
    /// CO-009 (tarea 8.4): FUERA de sandbox (Production/Staging/entorno desconocido), la clave RSA
    /// de firma y validación se resuelve EN EL ARRANQUE — fail-fast: sin <c>Jwt:SigningKeyPem</c>
    /// el host no levanta, en lugar de fallar 500 en la primera petición autenticada. En
    /// Development/Test no se fuerza: la clave se genera y persiste en archivo en el primer uso
    /// (comportamiento de la tarea 3.2 intacto). Llamar tras <c>builder.Build()</c>.
    /// </summary>
    public static void WarmUpSigningKeys(IServiceProvider services, string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (Fixedfy.Infrastructure.Environments.SandboxEnvironments.IsSandbox(environmentName))
        {
            return;
        }

        // Emisión (generador) y validación (material compartido del esquema Bearer) comparten
        // <see cref="RsaSigningKeyProvider"/>: si cualquiera no puede resolver la clave, el
        // arranque falla aquí.
        _ = services.GetRequiredService<JwtSigningKeyMaterial>().ResolveSigningKeys();
        _ = services.GetRequiredService<Fixedfy.Application.Identity.Ports.IJwtTokenGenerator>();
    }
}

/// <summary>
/// Material de firma compartido con <see cref="JwtTokenGenerator"/>: lee <see cref="JwtOptions"/>
/// de la configuración ya construida (incluye las fuentes que añade <c>WebApplicationFactory</c>)
/// y carga la clave RSA una única vez, en el primer token validado.
/// </summary>
internal sealed class JwtSigningKeyMaterial : IDisposable
{
    private readonly IConfiguration _configuration;
    private readonly string? _environmentName;
    private readonly Lazy<(RSA Rsa, RsaSecurityKey Key)> _key;
    private JwtOptions? _options;

    public JwtSigningKeyMaterial(IConfiguration configuration, string? environmentName)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _environmentName = environmentName;
        _key = new Lazy<(RSA Rsa, RsaSecurityKey Key)>(CreateKey, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Opciones JWT resueltas de configuración. No cargan la clave RSA: permiten construir las
    /// opciones del esquema en entornos que todavía no han recibido una petición autenticada.
    /// </summary>
    public JwtOptions Options => _options ??=
        _configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();

    /// <summary>Claves candidatas para validar la firma; fuerza la carga perezosa de la RSA.</summary>
    public IEnumerable<SecurityKey> ResolveSigningKeys() => [_key.Value.Key];

    public void Dispose()
    {
        if (_key.IsValueCreated)
        {
            _key.Value.Rsa.Dispose();
        }
    }

    private (RSA Rsa, RsaSecurityKey Key) CreateKey()
    {
        var options = Options;
        var rsa = RsaSigningKeyProvider.Load(options, _environmentName);
        return (rsa, new RsaSecurityKey(rsa) { KeyId = options.KeyId });
    }
}
