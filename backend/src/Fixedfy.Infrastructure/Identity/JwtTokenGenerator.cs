using System.Security.Cryptography;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Emisión y validación de access tokens JWT RS256 (spec 002, tarea 2.3).
/// Claims: <c>sub</c>, <c>tenant_id</c>, <c>tenant_slug</c> (spec 003, H8), <c>jti</c>, <c>iat</c>,
/// <c>exp</c>, <c>iss</c>, <c>aud</c>.
/// </summary>
public sealed class JwtTokenGenerator : IJwtTokenGenerator, IDisposable
{
    public const string TenantIdClaim = "tenant_id";

    /// <summary>
    /// Claim del slug de la organización (spec 003, H8): se EMITE desde el snapshot de la
    /// membership resuelta en BD (login/refresh); el guard <c>X-Tenant-Slug</c> de Api lo contrasta
    /// claim-vs-cabecera sin lookup por petición. La constante es pública para que Api reutilice
    /// EXACTAMENTE el mismo literal que <c>JwtTenantContext.TenantSlugClaim</c>.
    /// </summary>
    public const string TenantSlugClaim = "tenant_slug";

    private readonly JwtOptions _jwtOptions;
    private readonly AuthOptions _authOptions;
    private readonly RSA _rsa;
    private readonly RsaSecurityKey _securityKey;
    private readonly SigningCredentials _signingCredentials;
    private readonly TimeProvider _timeProvider;

    public JwtTokenGenerator(
        IOptions<JwtOptions> jwtOptions,
        IOptions<AuthOptions> authOptions,
        string? environmentName = null,
        TimeProvider? timeProvider = null)
    {
        _jwtOptions = jwtOptions.Value;
        _authOptions = authOptions.Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _rsa = RsaSigningKeyProvider.Load(_jwtOptions, environmentName);
        _securityKey = new RsaSecurityKey(_rsa) { KeyId = _jwtOptions.KeyId };
        _signingCredentials = new SigningCredentials(_securityKey, SecurityAlgorithms.RsaSha256);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Slug vacío: nunca se emite un token sin tenant_slug.</exception>
    public AccessToken GenerateAccessToken(UserId userId, Guid tenantId, string tenantSlug, DateTimeOffset issuedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantSlug);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.Value.ToString()),
            new Claim(TenantIdClaim, tenantId.ToString()),
            new Claim(TenantSlugClaim, tenantSlug),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };

        var expires = issuedAt.UtcDateTime.AddMinutes(_authOptions.AccessTokenMinutes);

        // CO-S03 (tarea 8.4): `iat` LITERAL desde el reloj inyectado. El constructor por
        // parámetros de JwtSecurityToken estampa iat con DateTime.UtcNow interno (no inyectable);
        // el payload se construye explícitamente para que iat/nbf provengan de `issuedAt`.
        var header = new JwtHeader(_signingCredentials);
        var payload = new JwtPayload(
            _jwtOptions.Issuer,
            _jwtOptions.Audience,
            claims,
            notBefore: issuedAt.UtcDateTime,
            expires: expires,
            issuedAt: issuedAt.UtcDateTime);

        var token = new JwtSecurityToken(header, payload);

        var handler = new JwtSecurityTokenHandler();
        return new AccessToken(handler.WriteToken(token), new DateTimeOffset(expires, TimeSpan.Zero));
    }

    /// <summary>Valida firma, emisor, audiencia y vigencia. Devuelve <c>null</c> si no es válido.</summary>
    public ClaimsPrincipal? ValidateAccessToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        try
        {
            return handler.ValidateToken(
                token,
                new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = _jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = _jwtOptions.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = _securityKey,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero,
                    // BK-A03 (AUD-01): pinning de algoritmo — solo RS256, el mismo que usan las
                    // SigningCredentials de emisión (defensa en profundidad frente a tokens
                    // forjados con otra firma).
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    // Reloj inyectado: en producción es el del sistema; en tests, congelado.
                    LifetimeValidator = (notBefore, expires, _, _) =>
                    {
                        var now = _timeProvider.GetUtcNow().UtcDateTime;
                        return expires.HasValue
                               && expires.Value > now
                               && (notBefore is null || notBefore.Value <= now);
                    },
                },
                out _);
        }
        catch (SecurityTokenException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public void Dispose() => _rsa.Dispose();
}

/// <summary>
/// Carga la clave RSA de firma: PEM en configuración (Production/Key Vault) o, solo en
/// Development/Test, generación persistida en archivo temporal (design §10).
/// </summary>
/// <remarks>
/// Expuesto (tarea 3.2) para que la validación JWT Bearer de Api use EXACTAMENTE la misma clave
/// que <see cref="JwtTokenGenerator"/>, sin duplicar la decisión PEM-vs-archivo. No es un puerto de
/// Application: la emisión y la validación son infraestructura.
/// </remarks>
public static class RsaSigningKeyProvider
{
    private static readonly string DefaultKeyPath =
        Path.Combine(Path.GetTempPath(), "fixedfy-jwk.json");

    public static RSA Load(JwtOptions options, string? environmentName)
    {
        if (!string.IsNullOrWhiteSpace(options.SigningKeyPem))
        {
            var configured = RSA.Create();
            configured.ImportFromPem(options.SigningKeyPem);
            return configured;
        }

        if (Fixedfy.Infrastructure.Environments.SandboxEnvironments.IsSandbox(environmentName) is false)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKeyPem es obligatorio fuera de Development/Test (Key Vault/env).");
        }

        var path = string.IsNullOrWhiteSpace(options.SigningKeyPath) ? DefaultKeyPath : options.SigningKeyPath;
        if (File.Exists(path))
        {
            var fromFile = RSA.Create();
            fromFile.ImportFromPem(File.ReadAllText(path));
            return fromFile;
        }

        var generated = RSA.Create(2048);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, generated.ExportPkcs8PrivateKeyPem());
        return generated;
    }
}
