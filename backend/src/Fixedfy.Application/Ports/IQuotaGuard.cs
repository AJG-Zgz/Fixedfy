namespace Fixedfy.Application.Ports;

/// <summary>
/// Puerto de cuotas de billing desacoplado del ticketing (AGENTS.md §2 y §6; delta
/// <c>quota-guard</c> "Puerto de cuotas desacoplado"). Ticketing solo conoce esta interfaz y los
/// eventos de dominio: NUNCA tipos de Billing. Un proveedor nuevo (Stripe, manual, …) es una
/// implementación nueva en Infrastructure sin tocar consumidores (OCP).
/// </summary>
/// <remarks>
/// <para>
/// Semántica deliberada: <see cref="AllowCreateTicket"/> no "crea" ni consume cuota — es solo la
/// comprobación; el registro del uso es responsabilidad del caso de uso que persiste el ticket
/// (spec 003). Así el guard es idempotente y no castiga reintentos fallidos.
/// </para>
/// <para>
/// Contrato de la denegación: los métodos devuelven <c>false</c> y el consumidor lanza
/// <see cref="QuotaExceededException"/>, que la API mapea a <c>403 application/problem+json</c>
/// con <c>{ "code": "QuotaExceeded" }</c> (delta, "Cuota superada en mock"; el mapeo vive en
/// <c>ProblemDetailsSetup</c>, Api). Se usa bool — firma exacta del delta — en lugar de un
/// <c>Result</c> propio: el porqué de la denegación es uniforme (una cuota) y la excepción
/// tipada conserva el canal de errores sin introducir un tipo Result en esta fase (decisión D1b
/// del plan sigue pendiente para los casos de uso de negocio).
/// </para>
/// </remarks>
public interface IQuotaGuard
{
    /// <summary>
    /// <see langword="true"/> si el tenant puede crear un ticket más dentro de su plan/cuota
    /// mensual. Con <c>Billing:Enabled=false</c> siempre permite (NoOp).
    /// </summary>
    /// <param name="tenantId">Organización del contexto autenticado (nunca un valor del cliente).</param>
    bool AllowCreateTicket(Guid tenantId);

    /// <summary>
    /// <see langword="true"/> si el tenant puede adjuntar un fichero de <paramref name="bytes"/>
    /// dentro de su cuota de almacenamiento. <paramref name="bytes"/> negativos se deniegan.
    /// </summary>
    /// <param name="tenantId">Organización del contexto autenticado.</param>
    /// <param name="bytes">Tamaño del adjunto en bytes.</param>
    bool AllowAddAttachment(Guid tenantId, long bytes);

    /// <summary>
    /// <see langword="true"/> si el tenant puede incorporar un usuario más (invitación, spec 003
    /// §6: hook sin deuda de contrato; <c>Plan.MaxUsers</c> efectivo llega con 014). Con
    /// <c>Billing:Enabled=false</c> siempre permite (NoOp). Semántica idéntica a
    /// <see cref="AllowCreateTicket"/>: solo comprueba, no consume.
    /// </summary>
    /// <param name="tenantId">Organización del contexto autenticado (nunca un valor del cliente).</param>
    bool AllowInviteUser(Guid tenantId);
}
