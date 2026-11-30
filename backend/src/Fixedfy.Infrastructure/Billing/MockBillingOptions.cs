namespace Fixedfy.Infrastructure.Billing;

/// <summary>
/// Límites del proveedor Mock de desarrollo/pruebas (delta <c>quota-guard</c> "Billing activo en
/// modo mock": límites configurables; el <c>Plan</c> completo con cuotas reales es spec 002,
/// decisión P1). Claves de configuración: <c>Billing:Mock:MaxTicketsPerMonth</c> y
/// <c>Billing:Mock:MaxAttachmentBytes</c>.
/// </summary>
/// <remarks>
/// Defectos explícitos y seguros: si falta la clave no se permite "infinito" ni se deniega todo —
/// se aplican estos valores documentados, que solo tienen efecto con <c>Billing:Enabled=true</c>
/// en dev/test.
/// </remarks>
public sealed class MockBillingOptions
{
    /// <summary>Sección de configuración de los límites del mock.</summary>
    public const string SectionName = "Billing:Mock";

    /// <summary>Tickets máximos por tenant y mes natural (UTC) cuando la clave no está definida.</summary>
    public const int DefaultMaxTicketsPerMonth = 100;

    /// <summary>Tamaño máximo de un adjunto en bytes (10 MiB) cuando la clave no está definida.</summary>
    public const long DefaultMaxAttachmentBytes = 10L * 1024 * 1024;

    /// <summary>Cuota mensual de creación de tickets.</summary>
    public int MaxTicketsPerMonth { get; init; } = DefaultMaxTicketsPerMonth;

    /// <summary>Límite de tamaño por adjunto, en bytes.</summary>
    public long MaxAttachmentBytes { get; init; } = DefaultMaxAttachmentBytes;
}
