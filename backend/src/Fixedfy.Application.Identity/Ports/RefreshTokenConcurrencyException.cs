namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// El almacén perdió una carrera de rotación/revocación (CO-004, triage 8.2): otro nodo ya
/// consumió el mismo refresh token y la escritura condicional (token de concurrencia) no
/// encontró la versión esperada. El handler la traduce a <c>TokenReused</c> (401).
/// </summary>
/// <remarks>
/// Vive en Application para que los handlers NO dependan de EF Core (AGENTS.md §2); cada
/// implementación del almacén traduce su excepción nativa (p. ej. <c>DbUpdateConcurrencyException</c>)
/// a esta.
/// </remarks>
public sealed class RefreshTokenConcurrencyException : Exception
{
    public RefreshTokenConcurrencyException(Exception innerException)
        : base("El refresh token fue consumido concurrentemente por otra operación.", innerException)
    {
    }
}
