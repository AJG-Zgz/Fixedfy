namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Contexto de la petición para auditoría (S-02): IP y User-Agent del cliente. Implementación en
/// BE-03/BE-04 (IHttpContextAccessor). Application NO accede a HttpContext (guard de capas).
/// </summary>
/// <remarks>
/// <para>
/// Es un mecanismo de REPLEGADO: los comandos de autenticación ya llevan <c>IpAddress</c>/
/// <c>UserAgent</c> como parámetros (patrón de 002/003) y esos valores tienen preferencia; el
/// puerto alimenta las columnas <c>AuditLogs.IpAddress/UserAgent</c> cuando el comando no las
/// trae (p. ej. comandos de sistema como el tick de retención, que quedan NULL a propósito).
/// </para>
/// <para>Minimización RGPD: solo se capturan para entradas de auditoría nuevas (S-02); el export devuelve <c>null</c> para históricos.</para>
/// </remarks>
public interface IIpContext
{
    /// <summary>Snapshot de la petición actual (IP y User-Agent; ambos pueden ser null).</summary>
    AuditRequestContext Snapshot { get; }
}

/// <summary>Datos de contexto de petición para auditoría (sin PII adicional).</summary>
public sealed record AuditRequestContext(string? IpAddress, string? UserAgent);
