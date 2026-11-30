using Fixedfy.Application.Ports;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Implementación nula de <see cref="ITenantContext"/>: sin contexto de tenant resuelto
/// (<see cref="TenantId"/> siempre <see langword="null"/>). Dos usos legítimos y honestos:
/// <list type="number">
/// <item>Defecto de composición hasta la tarea 3.5, cuando Api registre la implementación
/// derivada del claim <c>tenant_id</c> del JWT (deja de resolverse esta).</item>
/// <item>Design-time (<see cref="FixedfyDbContextDesignTimeFactory"/>), donde no existe petición
/// ni identidad.</item>
/// </list>
/// </summary>
/// <remarks>
/// Con esta implementación la convención produce un filtro que no coincide con ninguna fila —el
/// camino "sin contexto" jamás devuelve datos de ninguna organización (AGENTS.md §15: nunca un
/// acceso sin-filtro como alternativa). Verificado en los tres motores compilados: pliega a
/// <c>WHERE FALSE</c> / <c>WHERE 0 = 1</c> / <c>WHERE 0</c> tanto con columna
/// <c>OrganizationId</c> no nullable como nullable (CR-P1: sin la guarda de la convención, el caso
/// nullable habría emitido <c>WHERE OrganizationId IS NULL</c>, exponiendo las filas huérfanas de
/// todas las organizaciones). No es una implementación para features autenticadas: si
/// 3.5 no está cableada, las consultas legítimas devolverán vacío, que es el fallo seguro.
/// </remarks>
public sealed class NullTenantContext : ITenantContext
{
    /// <summary>Instancia compartida para design-time (tipo sin estado).</summary>
    public static NullTenantContext Instance { get; } = new();

    /// <inheritdoc />
    public Guid? TenantId => null;
}
