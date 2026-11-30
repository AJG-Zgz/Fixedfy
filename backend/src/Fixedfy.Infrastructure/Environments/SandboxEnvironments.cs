namespace Fixedfy.Infrastructure.Environments;

/// <summary>
/// Allowlist ÚNICA de entornos sandbox de Fixedfy (remediación BE-02/03/04 de la auditoría 10.2).
/// Sustituye las tres semánticas que coexistían (denylist <c>!IsProduction</c> para el seam de
/// pruebas y para Sqlite, allowlist local del seed, y la ausencia de gate en el billing Mock) por
/// UN solo predicado que consumen todos los gates por entorno:
/// <list type="bullet">
/// <item>Seam <c>/__test-only</c> (Api/Program.cs).</item>
/// <item>Proveedor de base de datos <c>Sqlite</c> (delta data-platform: "solo dev/test").</item>
/// <item>Seed de desarrollo (<c>DevSeedGate</c> delega aquí).</item>
/// <item>Proveedor de billing <c>Mock</c> (BE-04; Manual/Stripe son reales y no se gatean).</item>
/// </list>
/// </summary>
/// <remarks>
/// Semántica: <c>true</c> SOLO para los nombres explícitos <c>Development</c> o <c>Test</c>
/// (trim, case-insensitive). Nulo, vacío, desconocido, <c>Staging</c> o <c>Production</c> ⇒
/// <c>false</c>: FAIL-CLOSED por diseño — un entorno no reconocido no es "probablemente seguro",
/// simplemente no es sandbox. Vive en Infrastructure (namespace raíz de entorno = preocupación de
/// composición/hospedaje) porque lo consumen Api e Infrastructure; Application/Domain permanecen
/// agnósticos del hosting (guard de pureza 3.1).
/// </remarks>
public static class SandboxEnvironments
{
    /// <summary>Entorno ASP.NET Core de desarrollo.</summary>
    public const string Development = "Development";

    /// <summary>Entorno de pruebas (<c>Environments.Test</c> de la plataforma).</summary>
    public const string Test = "Test";

    /// <summary>
    /// <see langword="true"/> únicamente para <paramref name="environmentName"/> igual (tras trim,
    /// case-insensitive) a <see cref="Development"/> o <see cref="Test"/>.
    /// </summary>
    public static bool IsSandbox(string? environmentName)
    {
        var name = environmentName?.Trim();
        return string.Equals(name, Development, StringComparison.OrdinalIgnoreCase)
               || string.Equals(name, Test, StringComparison.OrdinalIgnoreCase);
    }
}
