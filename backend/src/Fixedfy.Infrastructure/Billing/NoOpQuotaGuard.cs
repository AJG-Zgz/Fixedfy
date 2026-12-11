using Fixedfy.Application.Ports;

namespace Fixedfy.Infrastructure.Billing;

/// <summary>
/// <see cref="IQuotaGuard"/> para <c>Billing:Enabled=false</c> (AGENTS.md §6; delta
/// <c>quota-guard</c> "Comportamiento con Billing desactivado"): permite toda operación sin tablas,
/// sin plan y sin proveedor. Sin estado y sin dependencias — por eso el modo desactivado no puede
/// requerir base de datos ni cadenas de conexión.
/// </summary>
public sealed class NoOpQuotaGuard : IQuotaGuard
{
    /// <inheritdoc />
    public bool AllowCreateTicket(Guid tenantId) => true;

    /// <inheritdoc />
    public bool AllowAddAttachment(Guid tenantId, long bytes) => true;

    /// <inheritdoc />
    public bool AllowInviteUser(Guid tenantId) => true;
}
