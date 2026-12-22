using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Notification;

/// <summary>
/// Códigos de error del contexto Notification (spec 009). Los usa la API (T3) para mapear
/// <c>Result</c> fallidos a <c>ProblemDetails</c> con la extensión <c>code</c>.
/// </summary>
/// <remarks>
/// Notas de enrutado HTTP para T3 (contrato spec §4):
/// <list type="bullet">
/// <item><see cref="NotFound"/> → <c>404</c> IDÉNTICO para id inexistente, de otro tenant y
/// AJENA (de otro usuario) — sin oráculo cross-tenant/cross-user (US-4/US-5).</item>
/// <item>El error de máquina de Domain (<c>Notification.InvalidTransition</c>, propagado tal
/// cual por el handler de lectura) → <c>409</c>: estado de entrega no marca-able como leído
/// (email Pending/Failed/Dead).</item>
/// <item><see cref="NoTenantContext"/> es defensa en profundidad (la puerta de sesión de Api
/// nunca deja pasar peticiones sin tenant resuelto): T3 lo trata como <c>403</c> si algún día
/// alcanza la capa de casos de uso (patrón de los demás contextos, p. ej. Ticketing).</item>
/// </list>
/// </remarks>
public static class NotificationErrors
{
    /// <summary>US-4/US-5: 404 uniforme — inexistente, cross-tenant y AJENA devuelven el MISMO error.</summary>
    public static readonly Error NotFound =
        new("Notification.NotFound", "Notification not found");

    /// <summary>
    /// Defensa en profundidad (AGENTS §15): <c>ITenantContext</c> sin tenant resuelto. Código
    /// propio del contexto (Notification no referencia a Application.Ticketing para reusar el
    /// alias de 005).
    /// </summary>
    public static readonly Error NoTenantContext =
        new("Notification.NoTenantContext", "No tenant context resolved");
}
