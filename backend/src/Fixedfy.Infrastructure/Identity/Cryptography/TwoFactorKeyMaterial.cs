using System.Text;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Infrastructure.Environments;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Identity.Cryptography;

/// <summary>
/// Opciones de la clave maestra de protección de secretos (spec 004, D5/H-02): la clave vive en
/// <c>Identity:TwoFactor:EncryptionKey</c> (env/KeyVault, base64 de 32 bytes) — JAMÁS un valor
/// por defecto. La sección es la MISMA que <see cref="TwoFactorOptions"/> (el flag
/// <c>EnforceForTenantAdmin</c> también vive ahí): Application es dueña de la política del gate,
/// Infrastructure de la clave criptográfica; por eso se bindean dos clases distintas sobre la
/// misma sección.
/// </summary>
public sealed class TwoFactorKeyOptions
{
    public const string SectionName = TwoFactorOptions.SectionName;

    /// <summary>Clave maestra AES-256, base64 (32 bytes). Obligatoria; validada al arranque.</summary>
    public string? EncryptionKey { get; set; }
}

/// <summary>
/// Parseo y VALIDACIÓN fail-fast de la clave maestra (H-02): falta / base64 inválido / longitud
/// ≠ 32 bytes son errores de ARRANQUE con mensaje accionable, nunca un cifrado con clave por
/// defecto ni un fallo tardío en la primera petición de setup.
/// </summary>
public static class EncryptionKeyParser
{
    /// <summary>Tamaño exacto de la clave maestra AES-256 (bytes).</summary>
    public const int KeySizeBytes = 32;

    /// <summary>
    /// BE-A-03 (AUD-01): deny-list de la clave SOLO-DESARROLLO petrificada en
    /// <c>backend/src/Fixedfy.Api/appsettings.Development.json</c> (misma constante en
    /// <c>FixedfyApiFactory.DevelopmentEncryptionKey</c>). Si un operador copia ese valor a un
    /// entorno real, la clave pública del repo quedaría protegiendo TODOS los secretos TOTP.
    /// ⚠️ Sincronizar a mano: si cambia el valor de appsettings.Development.json, cambiar aquí
    /// (Infrastructure no puede referenciar el proyecto Api para mantener el acoplamiento mínimo).
    /// </summary>
    public const string DevelopmentRepositoryKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    public static byte[] Parse(string? raw, string configurationKey)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(
                $"Falta la clave de protección de secretos '{configurationKey}'. " +
                "Genérala con un generador criptográfico (p. ej. `openssl rand -base64 32`) " +
                "y provéela por env/KeyVault. NO existe valor por defecto (H-02).");
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(raw);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException(
                $"La clave '{configurationKey}' debe ser base64 válido de 32 bytes (256 bits).", exception);
        }

        if (key.Length != KeySizeBytes)
        {
            throw new InvalidOperationException(
                $"La clave '{configurationKey}' debe decodificar a exactamente {KeySizeBytes} bytes " +
                $"(AES-256); longitud recibida: {key.Length} bytes.");
        }

        return key;
    }
}

/// <summary>
/// Validador de opciones (<c>IValidateOptions</c>) registrado en la composición: al resolver
/// <see cref="TwoFactorKeyOptions"/> la clave se valida (fail-fast con mensaje accionable,
/// H-02). El registro se hace en <c>AddFixedfyIdentity</c> (que pasa el nombre de entorno);
/// el host de Api (BE-04) puede además invocar <c>ValidateOnStart()</c> para que el fallo sea de
/// ARRANQUE en caliente (Infrastructure no referencia Hosting.Abstractions, mismo patrón que el
/// seed).
/// <para>
/// BE-A-03 (AUD-01): FUERA de sandbox (allowlist <see cref="SandboxEnvironments"/>, fail-closed:
/// nulo/desconocido ⇒ no sandbox) la clave EXACTA del repo (<see
/// cref="EncryptionKeyParser.DevelopmentRepositoryKey"/>) se RECHAZA aunque sea criptográficamente
/// válida — un error de operador no puede poner la clave pública del repo a cargo de los secretos
/// TOTP de producción. En Development/Test sigue siendo válida (quickstart).
/// </para>
/// </summary>
public sealed class TwoFactorKeyOptionsValidator(string? environmentName) : IValidateOptions<TwoFactorKeyOptions>
{
    public ValidateOptionsResult Validate(string? name, TwoFactorKeyOptions options)
    {
        try
        {
            EncryptionKeyParser.Parse(options.EncryptionKey, TwoFactorKeyOptions.SectionName + ":EncryptionKey");

            if (!SandboxEnvironments.IsSandbox(environmentName)
                && string.Equals(
                    options.EncryptionKey,
                    EncryptionKeyParser.DevelopmentRepositoryKey,
                    StringComparison.Ordinal))
            {
                return ValidateOptionsResult.Fail(
                    $"La clave '{TwoFactorKeyOptions.SectionName}:EncryptionKey' configurada es la clave " +
                    "de desarrollo del repo, que NO es válida fuera de sandbox (Development/Test). " +
                    "Provisiona una clave propia por env/KeyVault (p. ej. `openssl rand -base64 32`).");
            }

            return ValidateOptionsResult.Success;
        }
        catch (InvalidOperationException exception)
        {
            return ValidateOptionsResult.Fail(exception.Message);
        }
    }
}

/// <summary>
/// Material de clave de 2FA (spec 004, ARCH-01/H-01/H-02): valida la clave maestra al construirse
/// (fail-fast, sin default) y DERIVA por HKDF (Extract + Expand, salt vacío explícito, etiqueta
/// en <c>info</c>) las subclaves separadas por dominio:
/// <list type="bullet">
/// <item><c>totp-encryption</c>: cifrado en reposo del secreto TOTP (AES-256-GCM,
/// <c>AesGcmSecretProtector</c>).</item>
/// <item><c>recovery-mac</c>: HMAC-SHA256 de los códigos de recuperación
/// (<c>RecoveryCodeGenerator</c>, H-18).</item>
/// </list>
/// La separación de subclaves evita reusar una misma clave en primitivas distintas (SEC-01/S-13).
/// </summary>
public sealed class TwoFactorKeyMaterial
{
    public const string TotpEncryptionLabel = "totp-encryption";
    public const string RecoveryMacLabel = "recovery-mac";

    private const int SubKeySizeBytes = 32;

    public byte[] MasterKey { get; }

    public TwoFactorKeyMaterial(IOptions<TwoFactorKeyOptions> options)
    {
        // Validación redundante con <see cref="TwoFactorKeyOptionsValidator"/> (defensa en
        // profundidad): una construcción directa en tests no puede saltarse el fail-fast.
        MasterKey = EncryptionKeyParser.Parse(
            options.Value.EncryptionKey,
            TwoFactorKeyOptions.SectionName + ":EncryptionKey");
    }

    /// <summary>Subclave HKDF de la etiqueta dada (32 bytes, HMAC-SHA256).</summary>
    public byte[] DeriveSubKey(string label)
        => HkdfKeyDeriver.Derive(MasterKey, Encoding.ASCII.GetBytes(label), SubKeySizeBytes);

    /// <summary>Subclave de CIFRADO del secreto TOTP (AES-256-GCM, D5/H-02).</summary>
    public byte[] TotpEncryptionSubKey => DeriveSubKey(TotpEncryptionLabel);

    /// <summary>Subclave de MAC de los códigos de recuperación (HMAC-SHA256, D6/H-18).</summary>
    public byte[] RecoveryMacSubKey => DeriveSubKey(RecoveryMacLabel);
}
