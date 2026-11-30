using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Billing;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fixedfy.Infrastructure.Tests.Billing;

/// <summary>
/// Tarea 4.1 (rojo) — registro condicional de cuotas (delta <c>quota-guard</c> + AGENTS.md §6):
/// <c>Billing:Enabled=false</c> (defecto) ⇒ <see cref="NoOpQuotaGuard"/> sin tablas ni proveedor;
/// <c>Enabled=true, Provider=Mock</c> ⇒ <see cref="MockBillingProvider"/> con límites desde config;
/// proveedor desconocido ⇒ fallo explícito en resolución (OCP: nuevo proveedor = clase nueva +
/// clave en la fábrica, nunca `if provider==` fuera de ella).
/// </summary>
/// <remarks>
/// Sin BD real (P1): solo composición DI. Las claves de base de datos/almacenamiento se siembran
/// como texto porque el selector de proveedor lee su configuración DEFERIDO (al primer uso de
/// DbContext/IFileStorage, no al resolver <see cref="IQuotaGuard"/>).
/// </remarks>
public sealed class QuotaGuardCompositionTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void BillingComposition_EnabledMissing_DefaultsToNoOpWithoutTables()
    {
        // Sin clave Billing:Enabled ⇒ defecto desactivado (AGENTS §6: la plataforma funciona sin Billing).
        using var provider = BuildHost();

        var guard = provider.GetRequiredService<IQuotaGuard>();

        Assert.IsType<NoOpQuotaGuard>(guard);
        Assert.True(guard.AllowCreateTicket(TenantA));
    }

    [Fact]
    public void BillingComposition_MockProvider_ResolvesConfiguredLimits()
    {
        using var provider = BuildHost(new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
            ["Billing:Provider"] = "Mock",
            ["Billing:Mock:MaxTicketsPerMonth"] = "0",
            ["Billing:Mock:MaxAttachmentBytes"] = "10",
        });

        var guard = provider.GetRequiredService<IQuotaGuard>();

        Assert.IsType<MockBillingProvider>(guard);
        Assert.False(guard.AllowCreateTicket(TenantA));      // límite 0 ⇒ agotado desde el inicio.
        Assert.True(guard.AllowAddAttachment(TenantA, 10));
        Assert.False(guard.AllowAddAttachment(TenantA, 11));
    }

    /// <summary>Límites ausentes con Mock activo ⇒ defectos explícitos y seguros (no infinito, no 0).</summary>
    [Fact]
    public void BillingComposition_MockProviderWithoutLimits_UsesSafeDefaults()
    {
        using var provider = BuildHost(new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
            ["Billing:Provider"] = "Mock",
        });

        var guard = (MockBillingProvider)provider.GetRequiredService<IQuotaGuard>();

        Assert.True(guard.AllowAddAttachment(TenantA, 10L * 1024 * 1024));
        Assert.False(guard.AllowAddAttachment(TenantA, (10L * 1024 * 1024) + 1));

        guard.RecordTicketCreated(TenantA);
        Assert.True(guard.AllowCreateTicket(TenantA));
    }

    [Fact]
    public void BillingComposition_UnknownProvider_FailsOnResolveWithoutIfProviderInConsumers()
    {
        using var provider = BuildHost(new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
            ["Billing:Provider"] = "Stripe", // roadmap, no implementado en 001 (plan §6).
        });

        var failure = Record.Exception(() => provider.GetRequiredService<IQuotaGuard>());

        var invalid = Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains("Stripe", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BillingComposition_EnabledTrue_ProviderMissing_FailsOnResolve()
    {
        using var provider = BuildHost(new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
        });

        var failure = Record.Exception(() => provider.GetRequiredService<IQuotaGuard>());

        Assert.IsType<InvalidOperationException>(failure);
    }

    private static ServiceProvider BuildHost(IReadOnlyDictionary<string, string?>? billingSettings = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Postgres",
            ["ConnectionStrings:Database"] = "Host=localhost;Database=fixedfy_quota_tests",
            ["Storage:Provider"] = "Local",
        };

        foreach (var (key, value) in billingSettings ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var configuration = new InMemoryConfiguration(settings);

        var services = new ServiceCollection();
        services.AddFixedfyInfrastructure(configuration, environmentName: "Test");
        return services.BuildServiceProvider();
    }
}
