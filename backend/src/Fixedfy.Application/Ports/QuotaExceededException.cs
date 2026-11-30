namespace Fixedfy.Application.Ports;

/// <summary>
/// Excepción de negocio cuando un <see cref="IQuotaGuard"/> deniega una operación por cuota
/// (delta <c>quota-guard</c> "Cuota superada en mock"). Vive junto al puerto — no en Billing —
/// para que cualquier consumidor (minimal API, handler MediatR, job) la lance sin referenciar el
/// proveedor (AGENTS.md §2: Ticketing jamás referencia Billing).
/// </summary>
/// <remarks>
/// La capa Api la mapea a <c>403 application/problem+json</c> con <c>{ "code": "QuotaExceeded" }</c>
/// (<c>ProblemDetailsSetup</c>). El mensaje lleva solo identificadores opacos y el nombre de la
/// cuota: nunca PII ni umbrales de otros tenants (OWASP: no filtrar límites ajenos).
/// </remarks>
/// <param name="tenantId">Organización cuya cuota se agotó.</param>
/// <param name="quota">Cuota incumplida (p. ej. <c>MaxTicketsPerMonth</c>).</param>
public sealed class QuotaExceededException(Guid tenantId, string quota)
    : Exception($"Cuota '{quota}' superada para el tenant {tenantId:D}.")
{
    /// <summary>Código de problema del contrato (AGENTS.md §6): va en el ProblemDetails como <c>code</c>.</summary>
    public const string ProblemCode = "QuotaExceeded";

    /// <summary>Organización afectada (opaque id; no es PII de cliente final).</summary>
    public Guid TenantId { get; } = tenantId;

    /// <summary>Nombre de la cuota incumplida.</summary>
    public string Quota { get; } = quota;

    /// <summary>Código estable del problema: <see cref="ProblemCode"/>.</summary>
    public string Code => ProblemCode;
}
