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

    // ------------------------------------------------------------------ Spec 004: rate-limits de 2FA/privacidad
    //
    // Particiones declaradas en Application (H-15); la implementación multi-instancia del
    // IRateLimiter sigue siendo deuda F-03 de 003. 429 + Retry-After los resuelve Api.

    /// <summary>US-1 setup: 5/hora por usuario (la partición es solo usuario; el actor viene del token).</summary>
    public int RateLimitTwoFactorSetupMax { get; set; } = 5;
    public int RateLimitTwoFactorSetupWindowMinutes { get; set; } = 60;

    /// <summary>US-1 activate: 10/15min por usuario Y por IP (doble partición).</summary>
    public int RateLimitTwoFactorActivateMax { get; set; } = 10;
    public int RateLimitTwoFactorActivateWindowMinutes { get; set; } = 15;

    /// <summary>US-4 regeneración de códigos: 5/hora por usuario.</summary>
    public int RateLimitTwoFactorRegenerateMax { get; set; } = 5;
    public int RateLimitTwoFactorRegenerateWindowMinutes { get; set; } = 60;

    /// <summary>US-5 desactivación: 5/hora por usuario.</summary>
    public int RateLimitTwoFactorDisableMax { get; set; } = 5;
    public int RateLimitTwoFactorDisableWindowMinutes { get; set; } = 60;

    /// <summary>US-2 verify: 10/15min por usuario+IP cuando el challenge es válido.</summary>
    public int RateLimitTwoFactorVerifyMax { get; set; } = 10;
    public int RateLimitTwoFactorVerifyWindowMinutes { get; set; } = 15;

    /// <summary>S-08: techo grueso SOLO por IP sobre verify (~100/min) contra la fragmentación de la partición IP+hash.</summary>
    public int RateLimitVerifyIpCeilingPerMinute { get; set; } = 100;

    /// <summary>US-6 export: 5/hora por usuario.</summary>
    public int RateLimitExportMax { get; set; } = 5;
    public int RateLimitExportWindowMinutes { get; set; } = 60;

    /// <summary>US-7 DELETE /me: 3/hora por usuario.</summary>
    public int RateLimitDeleteAccountMax { get; set; } = 3;
    public int RateLimitDeleteAccountWindowMinutes { get; set; } = 60;

    /// <summary>TTL del challenge de login (US-2: 5 minutos en MVP).</summary>
    public int TwoFactorChallengeTtlSeconds { get; set; } = 300;

    /// <summary>Tamaño del bloque de códigos de recuperación (US-1/US-4: 10).</summary>
    public int RecoveryCodeCount { get; set; } = 10;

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
