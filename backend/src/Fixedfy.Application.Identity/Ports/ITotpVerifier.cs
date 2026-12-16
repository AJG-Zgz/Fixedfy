namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Verificación TOTP RFC 6238 (spec 004, D5): HMAC-SHA1, 6 dígitos, período 30 s, ventana ±1,
/// comparación en tiempo constante (S-06). La implementación (BE-03: <c>Rfc6238TotpVerifier</c>)
/// es la dueña del algoritmo; Application solo decide el flujo con el resultado booleano.
/// </summary>
/// <remarks>
/// <para>
/// S-10 (decisión explícita, SEC-01): NO se rechaza el reuso de un mismo código dentro de la
/// ventana (no se guarda el último timestep); aceptado a L2 por rotación de 30 s + rate-limit.
/// </para>
/// </remarks>
public interface ITotpVerifier
{
    /// <param name="base32Secret">Secreto Base32 (RFC 4648) en claro, descifrado por Application.</param>
    /// <param name="code">Código propuesto por el cliente (6 dígitos; se normaliza en la implementación).</param>
    /// <param name="now">Instante de verificación (reloj inyectado; testeable, AGENTS §4).</param>
    bool Verify(string base32Secret, string code, DateTimeOffset now);
}
