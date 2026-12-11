namespace Fixedfy.Application.Identity.Options;

/// <summary>Política de autenticación (lockout, rate limit y vida de tokens).</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    public int LockoutMaxAttempts { get; set; } = 5;
    public int LockoutWindowMinutes { get; set; } = 15;
    public int RateLimitLoginMax { get; set; } = 10;
    public int RateLimitWindowMinutes { get; set; } = 15;

    /// <summary>Provisioning self-service (spec 003 US-1): máx. 5 por IP; los 409 también consumen.</summary>
    public int RateLimitProvisioningMax { get; set; } = 5;

    /// <summary>Ventana del rate limit de provisioning (60 minutos).</summary>
    public int RateLimitProvisioningWindowMinutes { get; set; } = 60;

    /// <summary>Cambio de contraseña (spec 003 US-6/F-07): máx. 5 por usuario Y por IP (doble partición).</summary>
    public int RateLimitChangePasswordMax { get; set; } = 5;

    /// <summary>Ventana del rate limit de change-password (1 minuto).</summary>
    public int RateLimitChangePasswordWindowMinutes { get; set; } = 1;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
}

/// <summary>Configuración de firma/validación JWT RS256.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "Fixedfy";
    public string Audience { get; set; } = "FixedfyApi";
    public string KeyId { get; set; } = "fixedfy-rsa";

    /// <summary>PEM PKCS#8 de la clave privada. Obligatorio en Production (Key Vault/env).</summary>
    public string? SigningKeyPem { get; set; }

    /// <summary>Ruta del PEM en Development/Test cuando no hay clave en configuración.</summary>
    public string? SigningKeyPath { get; set; }
}

/// <summary>Parámetros Argon2id (OWASP: 64 MiB, 3 iteraciones, paralelismo 4, sal 16 B).</summary>
public sealed class Argon2Options
{
    public const string SectionName = "Argon2";

    public int MemoryKb { get; set; } = 65536;
    public int Iterations { get; set; } = 3;
    public int Parallelism { get; set; } = 4;
    public int SaltSize { get; set; } = 16;
}
