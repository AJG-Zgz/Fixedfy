namespace Fixedfy.Infrastructure.Storage;

/// <summary>
/// Opciones del proveedor local de almacenamiento (configuración <c>Storage:Local</c>,
/// variable de entorno <c>Storage__Local__Path</c>).
/// </summary>
public sealed class LocalFileStorageOptions
{
    /// <summary>Sección de configuración asociada.</summary>
    public const string SectionName = "Storage:Local";

    /// <summary>
    /// Raíz de almacenamiento. Si es relativa se resuelve contra el directorio base de la
    /// aplicación (<c>AppContext.BaseDirectory</c>), de modo que por defecto los ficheros caen
    /// bajo <c>bin/.../storage</c> y nunca ensucian el árbol controlado por git.
    /// </summary>
    public string RootPath { get; set; } = DefaultRootPath;

    /// <summary>Tamaño máximo aceptado por objeto. Defensa frente a agotamiento de disco.</summary>
    public long MaxFileSizeBytes { get; set; } = 10L * 1024 * 1024;

    /// <summary>Nombre de la sonda de readiness dentro de la raíz.</summary>
    internal const string ReadinessProbeFileName = ".fixedfy-readiness-probe";

    internal const string DefaultRootPath = "storage";
}
