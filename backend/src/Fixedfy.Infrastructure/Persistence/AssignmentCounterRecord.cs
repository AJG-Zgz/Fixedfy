namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Fila del contador de round-robin por <c>(OrganizationId, CategoryId)</c>
/// (<c>AssignmentCounters</c>, spec 007 D3). <b>Registro de Infrastructure</b> (patrón
/// <c>ReferenceCounterRecord</c> de 006): Domain.Ticketing NO conoce persistencia (AGENTS §2) —
/// Application solo consume el puerto <c>IAssignmentCounter</c>, que habla en <see langword="int"/>.
/// La clave ES la pareja (organización, categoría) — una fila por categoría del tenant — así que
/// esta entidad queda sujeta a <see cref="TenantModelConvention"/> (filtro global + índice) por
/// declarar la propiedad <c>OrganizationId</c> no nullable.
/// </summary>
/// <remarks>
/// <para>
/// <b>Incremento atómico</b>: el valor de <see cref="LastNumber"/> SOLO cambia por la sentencia
/// <c>ExecuteUpdate</c> de <c>EfAssignmentCounter</c> (SQL parametrizado traducido por cada
/// proveedor — sin SQL crudo ni específico de motor, AGENTS §4); dos transacciones concurrentes
/// se serializan en el candado de fila del UPDATE y consumen índices DISTINTOS.
/// </para>
/// <para>
/// <b>Semántica del valor inicial</b>: una fila ausente equivale a <c>LastNumber = 0</c> y el
/// primer consumo del índice es el 0. La materialización del upsert ya RESERVA ese primer
/// consumo (como el «número 1» de <c>ReferenceCounterRecord</c>): la fila nace con
/// <see cref="LastNumber"/> = 1 (0 consumido + 1 incremento) y el índice devuelto es 0. Con el
/// pool cambiante entre peticiones el índice sigue siendo válido porque el MÓDULO se aplica al
/// LEER, no al almacenar (contrato del puerto <c>IAssignmentCounter</c>).
/// </para>
/// <para>
/// <see cref="Version"/> es el token de concurrencia optimista (patrón
/// <c>ReferenceCounterRecord.Version</c>/<c>RefreshToken.Version</c>) para mutaciones futuras
/// por change tracker; el UPDATE atómico lo incrementa por sí mismo.
/// </para>
/// </remarks>
public sealed class AssignmentCounterRecord
{
    /// <summary>Organización propietaria del contador (primera mitad de la clave primaria).</summary>
    public Guid OrganizationId { get; private set; }

    /// <summary>Categoría de la taxonomía 005 cuyo pool rota (segunda mitad de la clave primaria).</summary>
    public Guid CategoryId { get; private set; }

    /// <summary>Número de consumos ya realizados por la pareja (0 = fila ausente; fila nueva = 1).</summary>
    public int LastNumber { get; private set; }

    /// <summary>Token de concurrencia optimista (patrón 003/006).</summary>
    public int Version { get; private set; }

    private AssignmentCounterRecord() { } // EF Core

    private AssignmentCounterRecord(Guid organizationId, Guid categoryId)
    {
        OrganizationId = organizationId;
        CategoryId = categoryId;
        // La materialización ya RESERVA el primer índice (0): fila con LastNumber = 1.
        LastNumber = 1;
        Version = 1;
    }

    /// <summary>
    /// Crea la fila inicial de la pareja con <see cref="LastNumber"/> = 1: el upsert del
    /// contador ya devuelve el índice RESERVADO (0), no el último emitido (contrato del puerto).
    /// </summary>
    public static AssignmentCounterRecord CreateInitial(Guid organizationId, Guid categoryId) =>
        new(organizationId, categoryId);
}
