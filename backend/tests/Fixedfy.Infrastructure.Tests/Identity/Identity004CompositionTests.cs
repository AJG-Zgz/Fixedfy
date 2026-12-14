using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Identity.Cryptography;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Identity;

/// <summary>
/// Composición DI de BE-03 (spec 004, transición PortGuards): los 5 puertos nuevos que los
/// handlers de BE-02 consumen con <c>PortGuards.Required(...)</c> quedan REGISTRADOS en
/// <c>AddFixedfyInfrastructure</c> — la resolución ya no salta el guard — y las opciones
/// nuevas bindean con defaults fail-closed.
/// </summary>
public sealed class Identity004CompositionTests
{
    /// <summary>Clave maestra de prueba (la petrificada en HkdfKeyDeriverTests).</summary>
    private const string TestMasterKeyBase64 = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    private const string SandboxConfigurationKeyPrefix = "";

    [Fact]
    public void Composition_ResolvesAllNewTwoFactorAndPrivacyPorts()
    {
        using var provider = BuildProvider();

        Assert.IsType<AesGcmSecretProtector>(provider.GetRequiredService<ISecretProtector>());
        Assert.IsType<Rfc6238TotpVerifier>(provider.GetRequiredService<ITotpVerifier>());
        Assert.IsType<TotpSecretGenerator>(provider.GetRequiredService<ITotpSecretGenerator>());
        Assert.IsType<RecoveryCodeGenerator>(provider.GetRequiredService<IRecoveryCodeGenerator>());
        Assert.IsType<ChallengeTokenGenerator>(provider.GetRequiredService<IChallengeTokenGenerator>());

        // Los puertos scoped de lectura/retención (BE-04 los consumirá desde los endpoints):
        // se resuelven desde un scope (con una BD en memoria para no depender de servidor).
        using var scope = provider.CreateScope();
        Assert.IsType<EfAuditLogReader>(scope.ServiceProvider.GetRequiredService<IAuditLogReader>());
        Assert.IsType<RetentionCandidateStore>(scope.ServiceProvider.GetRequiredService<IRetentionCandidateStore>());

        // El runner puro del job está registrado (el adaptador IHostedService es de BE-04).
        Assert.IsType<RetentionAnonymizationJobRunner>(
            provider.GetRequiredService<RetentionAnonymizationJobRunner>());
    }

    /// <summary>Los puertos quedan operativos: el protector cifró y descifró con la clave de
    /// configuración (HKDF + AES-256-GCM completos, sin defaults).</summary>
    [Fact]
    public void Composition_SecretProtector_IsOperational()
    {
        using var provider = BuildProvider();
        var protector = provider.GetRequiredService<ISecretProtector>();

        const string secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

        Assert.Equal(secret, protector.Unprotect(protector.Protect(secret)));
    }

    /// <summary>Defaults fail-closed (D8/US-8): <c>EnforceForTenantAdmin=true</c> y
    /// <c>Retention Enabled=true / Days=90</c> cuando la configuración no dice otra cosa.</summary>
    [Fact]
    public void Composition_TwoFactorAndRetentionOptions_HaveFailClosedDefaults()
    {
        using var provider = BuildProvider();

        var twoFactor = provider.GetRequiredService<IOptions<TwoFactorOptions>>().Value;
        Assert.True(twoFactor.EnforceForTenantAdmin);

        var retention = provider.GetRequiredService<IOptions<RetentionOptions>>().Value;
        Assert.True(retention.Enabled);
        Assert.Equal(90, retention.Days);
    }

    /// <summary>H-02: sin <c>Identity:TwoFactor:EncryptionKey</c> la resolución del protector
    /// falla en CERRADO con mensaje accionable (la validación de opciones está registrada).</summary>
    [Fact]
    public void Composition_MissingEncryptionKey_FailsFastOnPortResolution()
    {
        using var provider = BuildProvider(includeEncryptionKey: false);

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<ISecretProtector>());

        Assert.Contains("Identity:TwoFactor:EncryptionKey", exception.Message, StringComparison.Ordinal);
    }

    // ---------- helpers ----------

    private static ServiceProvider BuildProvider(bool includeEncryptionKey = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = "DataSource=:memory:",
            ["Database:Provider"] = "Sqlite",
            ["Storage:Provider"] = "Local",
        };
        if (includeEncryptionKey)
        {
            values["Identity:TwoFactor:EncryptionKey"] = TestMasterKeyBase64;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFixedfyInfrastructure(new InMemoryConfiguration(values), environmentName: "Test");
        return services.BuildServiceProvider();
    }
}
