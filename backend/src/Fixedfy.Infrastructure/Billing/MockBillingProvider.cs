using System.Collections.Concurrent;
using Fixedfy.Application.Ports;

namespace Fixedfy.Infrastructure.Billing;

/// <summary>
/// Proveedor Mock de cuotas para desarrollo/pruebas (delta <c>quota-guard</c> "Comportamiento con
/// Billing activo en modo mock"; design 001 §6). Implementa <see cref="IQuotaGuard"/> con límites
/// de <see cref="MockBillingOptions"/> y contadores de uso EN MEMORIA del proceso, por tenant y
/// mes natural UTC (el reloj entra por <see cref="IDateTimeProvider"/>, tarea 3.2: testeable).
/// </summary>
/// <remarks>
/// <para>
/// Decisión P1 (sin tablas): el Mock NO persiste — reiniciar el proceso reinicia el uso. Es un
/// doble de desarrollo; los planes reales, su persistencia y el proveedor manual/Stripe son
/// spec 002. <see cref="RecordTicketCreated"/> modela el registro de uso que hará el caso de uso
/// de creación al persistir el ticket; <see cref="IQuotaGuard.AllowCreateTicket"/> no muta.
/// </para>
/// <para>
/// Aislamiento (OWASP §6): el consumo de un tenant jamás afecta a otro; ningún método expone el
/// uso de un tenant ajeno ni sus umbrales.
/// </para>
/// </remarks>
public sealed class MockBillingProvider : IQuotaGuard
{
    private readonly MockBillingOptions options;
    private readonly IDateTimeProvider clock;

    // Clave (tenant, año, mes UTC): la cuota es mensual por contrato (maxTicketsPerMonth).
    private readonly ConcurrentDictionary<(Guid TenantId, int Year, int Month), int> ticketsByTenantAndMonth = new();

    /// <summary>Crea el proveedor con límites explícitos y el reloj de la aplicación.</summary>
    public MockBillingProvider(MockBillingOptions options, IDateTimeProvider clock)
    {
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public bool AllowCreateTicket(Guid tenantId)
        => CurrentTicketUsage(tenantId) < options.MaxTicketsPerMonth;

    /// <inheritdoc />
    public bool AllowAddAttachment(Guid tenantId, long bytes)
        => bytes >= 0 && bytes <= options.MaxAttachmentBytes;

    /// <inheritdoc />
    /// <remarks>
    /// Sin límite de usuarios en el Mock (spec 003 §6: <c>Plan.MaxUsers</c> no existe hasta 014);
    /// el método existe como hook de contrato y siempre permite, igual que el NoOp.
    /// </remarks>
    public bool AllowInviteUser(Guid tenantId) => true;

    /// <summary>
    /// Registra un ticket creado por el tenant en el mes actual (uso simulado; solo dev/test).
    /// </summary>
    public void RecordTicketCreated(Guid tenantId)
    {
        var now = clock.UtcNow;
        ticketsByTenantAndMonth.AddOrUpdate(
            (tenantId, now.Year, now.Month),
            1,
            (_, used) => used + 1);
    }

    private int CurrentTicketUsage(Guid tenantId)
    {
        var now = clock.UtcNow;
        return ticketsByTenantAndMonth.GetValueOrDefault((tenantId, now.Year, now.Month));
    }
}
