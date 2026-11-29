namespace Fixedfy.Application.Ports;

/// <summary>
/// Puerto de contexto de tenant para el aislamiento multi-organización (AGENTS.md §3 y §15;
/// delta <c>multi-tenant-foundation</c>, "Origen confiable del contexto de tenant").
/// </summary>
/// <remarks>
/// <para>
/// El valor se deriva <b>siempre</b> de la identidad autenticada (claim <c>tenant_id</c> del JWT,
/// validado contra la cabecera <c>X-Tenant-Slug</c>): nunca de un identificador enviado en el
/// cuerpo o en parámetros, que no es autoridad. En esta fase el puerto queda definido aquí y el
/// cableado concreto en la API lo resuelve la tarea 3.5 (backend-implementer); Infrastructure lo
/// consume únicamente para la convención de filtrado.
/// </para>
/// <para>
/// <see langword="null"/> significa "sin contexto de tenant resuelto". La convención de
/// persistencia lo traduce a un filtro que no coincide con ninguna fila —nunca a "todas"—, de
/// modo que un camino sin contexto resuelto no puede leer datos de ninguna organización.
/// </para>
/// </remarks>
public interface ITenantContext
{
    /// <summary>
    /// Identificador de la organización del contexto de ejecución, o <see langword="null"/> si no
    /// hay contexto resuelto (design-time, arranque, o autenticación sin claim de tenant).
    /// </summary>
    Guid? TenantId { get; }
}
