using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Billing;
using Xunit;

namespace Fixedfy.Infrastructure.Tests.Billing;

/// <summary>
/// Tarea 4.1 (rojo) — delta <c>quota-guard</c>, "Comportamiento con Billing desactivado":
/// <c>NoOpQuotaGuard</c> permite toda operación sin tablas ni proveedor de billing (AGENTS.md §6).
/// </summary>
/// <remarks>
/// Que el constructor no reciba NINGUNA dependencia es parte del contrato: el modo desactivado no
/// puede requerir DbContext, planes ni cadenas de conexión.
/// </remarks>
public sealed class NoOpQuotaGuardTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void NoOpQuotaGuard_AnyTenant_AlwaysAllows()
    {
        var guard = new NoOpQuotaGuard();

        foreach (var tenant in new[] { TenantA, TenantB, Guid.Empty })
        {
            Assert.True(guard.AllowCreateTicket(tenant));

            // Tamaño arbitrario, incluidos extremos: 0 bytes, 1 byte, 10 GiB y long.MaxValue.
            foreach (var bytes in new[] { 0L, 1L, 10L * 1024 * 1024 * 1024, long.MaxValue })
            {
                Assert.True(guard.AllowAddAttachment(tenant, bytes));
            }
        }
    }
}

/// <summary>
/// Tarea 4.1 (rojo) — delta <c>quota-guard</c>, "Comportamiento con Billing activo en modo mock":
/// límites configurables en dev/test; al agotar <c>MaxTicketsPerMonth</c> el tenant es denegado con
/// el código <c>QuotaExceeded</c> (la forma HTTP 403 ProblemDetails se verifica end-to-end en
/// <c>Fixedfy.Api.Tests</c>). El mock es el único con contadores: en P1 no hay tablas, el uso vive
/// en memoria del proceso (decisión documentada).
/// </summary>
public sealed class MockBillingProviderTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly DateTimeOffset March2026 = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MockBillingProvider_LimitReached_DeniesWithQuotaExceeded()
    {
        var guard = new MockBillingProvider(
            new MockBillingOptions { MaxTicketsPerMonth = 2, MaxAttachmentBytes = 1024 },
            clock(March2026));

        // Patrón consumidor real (el mismo que ejercitará el seam y spec 003): Allow ⇒ false, el
        // caso de uso lanza la excepción tipada cuyo Code se mapea a 403 { "code": "QuotaExceeded" }.
        Assert.True(guard.AllowCreateTicket(TenantA));
        guard.RecordTicketCreated(TenantA);
        Assert.True(guard.AllowCreateTicket(TenantA));
        guard.RecordTicketCreated(TenantA);

        Assert.False(guard.AllowCreateTicket(TenantA));

        var failure = Record.Exception(() =>
        {
            if (!guard.AllowCreateTicket(TenantA))
            {
                throw new QuotaExceededException(TenantA, nameof(MockBillingOptions.MaxTicketsPerMonth));
            }
        });

        var quotaFailure = Assert.IsType<QuotaExceededException>(failure);
        Assert.Equal("QuotaExceeded", quotaFailure.Code);
    }

    /// <summary>Aislamiento (OWASP §6): el límite agotado de A no consume ni deniega el de B.</summary>
    [Fact]
    public void MockBillingProvider_TenantLimitExhausted_OtherTenantUnaffected()
    {
        var guard = new MockBillingProvider(
            new MockBillingOptions { MaxTicketsPerMonth = 1, MaxAttachmentBytes = long.MaxValue },
            clock(March2026));

        guard.RecordTicketCreated(TenantA);

        Assert.False(guard.AllowCreateTicket(TenantA));
        Assert.True(guard.AllowCreateTicket(TenantB));
    }

    /// <summary>
    /// La clave es mensual (el nombre del límite es <c>maxTicketsPerMonth</c>): UN solo proveedor
    /// con reloj congelado comprueba que, al pasar de marzo a abril (misma instancia), el conteo
    /// no se arrastra — es exactamente lo que da sentido a que el mock dependa de
    /// <see cref="IDateTimeProvider"/> (tarea 3.2) y no de <c>DateTime.UtcNow</c>.
    /// </summary>
    [Fact]
    public void MockBillingProvider_MonthRollover_CountersReset()
    {
        var clock = new MutableClock(March2026);
        var guard = new MockBillingProvider(
            new MockBillingOptions { MaxTicketsPerMonth = 1, MaxAttachmentBytes = long.MaxValue },
            clock);

        guard.RecordTicketCreated(TenantA);
        Assert.False(guard.AllowCreateTicket(TenantA));

        clock.UtcNow = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.True(guard.AllowCreateTicket(TenantA));
    }

    [Fact]
    public void MockBillingProvider_AttachmentOverLimit_Denied()
    {
        var guard = new MockBillingProvider(
            new MockBillingOptions { MaxTicketsPerMonth = int.MaxValue, MaxAttachmentBytes = 1024 },
            clock(March2026));

        Assert.True(guard.AllowAddAttachment(TenantA, 1024));
        Assert.False(guard.AllowAddAttachment(TenantA, 1025));

        // Entrada inválida ⇒ deniega (no es trabajo del guard "arreglar" al cliente).
        Assert.False(guard.AllowAddAttachment(TenantA, -1));
    }

    private static IDateTimeProvider clock(DateTimeOffset now) => new MutableClock(now);

    private sealed class MutableClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }
}
