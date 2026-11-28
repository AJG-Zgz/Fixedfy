namespace Fixedfy.Application.Ports;

/// <summary>
/// Puerto estrecho de preparación de la base de datos. Application/Api consumen esta abstracción en
/// lugar del <c>DbContext</c>, prohibido fuera de Infrastructure (AGENTS.md §2).
/// </summary>
/// <remarks>
/// Contrato binario a propósito: un simple booleano no puede propagar cadenas de conexión, host,
/// usuario ni stack traces a la respuesta de salud (OWASP: errores sin información interna).
/// </remarks>
public interface IDatabaseReadinessProbe
{
    /// <summary>
    /// <see langword="true"/> si la base de datos responde dentro del tiempo concedido.
    /// Un <see langword="false"/> agrupa fallo de conexión, timeout y base de datos inexistente.
    /// </summary>
    Task<bool> IsReadyAsync(CancellationToken cancellationToken = default);
}
