namespace Fixedfy.Application.Identity.Security;

/// <summary>
/// Claves de partición del rate limiter para los endpoints de 2FA/privacidad (spec 004, H-15).
/// Constantes centralizadas: los tests de rate-limit (BE-02) y los smoke de Api (BE-05) asertan
/// contra estos prefijos. La implementación multi-instancia sigue siendo deuda F-03 de 003.
/// </summary>
public static class RateLimitKeys
{
    /// <summary>US-1 setup: solo usuario (el actor deriva del token; no hay IP de confianza relevante para el límite).</summary>
    public static string TwoFactorSetupUser(Guid userId) => $"ratelimit:2fa-setup:user:{userId}";

    /// <summary>US-1 activate: usuario (doble partición con IP).</summary>
    public static string TwoFactorActivateUser(Guid userId) => $"ratelimit:2fa-activate:user:{userId}";
    public static string TwoFactorActivateIp(string? ip) => $"ratelimit:2fa-activate:ip:{ip ?? "unknown"}";

    /// <summary>US-2 verify con challenge VÁLIDO: usuario + IP (10/15min).</summary>
    public static string TwoFactorVerifyUser(Guid userId) => $"ratelimit:2fa-verify:user:{userId}";
    public static string TwoFactorVerifyIp(string? ip) => $"ratelimit:2fa-verify:ip:{ip ?? "unknown"}";

    /// <summary>US-2 verify con challenge INVÁLIDO (sin usuario identificado): IP + hash del token (sin oráculo, H-06).</summary>
    public static string TwoFactorVerifyInvalidToken(string? ip, string tokenHash) =>
        $"ratelimit:2fa-verify:token:{ip ?? "unknown"}:{tokenHash}";

    /// <summary>S-08: techo grueso SOLO por IP sobre verify (~100/min), siempre evaluado.</summary>
    public static string TwoFactorVerifyIpCeiling(string? ip) =>
        $"ratelimit:2fa-verify:ip-ceiling:{ip ?? "unknown"}";

    /// <summary>US-4 regeneración de códigos: solo usuario.</summary>
    public static string TwoFactorRegenerateUser(Guid userId) => $"ratelimit:2fa-regen:user:{userId}";

    /// <summary>US-5 desactivación: solo usuario.</summary>
    public static string TwoFactorDisableUser(Guid userId) => $"ratelimit:2fa-disable:user:{userId}";

    /// <summary>US-6 export: solo usuario.</summary>
    public static string ExportUser(Guid userId) => $"ratelimit:export:user:{userId}";

    /// <summary>US-7 DELETE /me: solo usuario (3/h).</summary>
    public static string DeleteAccountUser(Guid userId) => $"ratelimit:delete-me:user:{userId}";
}
