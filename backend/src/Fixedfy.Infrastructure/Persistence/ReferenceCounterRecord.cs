namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Fila del contador de referencias por tenant (<c>ReferenceCounters</c>, spec 006, D1).
/// <b>Registro de Infrastructure</b> (patrón <c>AuditLogRecord</c> de 002): Domain.Ticketing NO
/// conoce persistencia (AGENTS §2) — Application solo consume el puerto
/// <c>IReferenceCounter</c>, que habla en <see langword="int"/>. La clave ES
/// <see cref="OrganizationId"/> (una fila por organización; el tenant manda), así que esta
/// entidad queda sujeta a <see cref="TenantModelConvention"/> (filtro global + índice) por
/// declarar la propiedad <c>OrganizationId</c> no nullable.
/// </summary>
/// <remarks>
/// <para>
/// <b>Incremento atómico</b>: el valor de <see cref="LastNumber"/> SOLO cambia por la sentencia
/// <c>ExecuteUpdate</c> de <c>EfReferenceCounter</c> (EF traduce la misma consulta a SQL
/// parametrizado y citado de cada motor — sin SQL crudo ni específico de motor, AGENTS §4);
/// dos transacciones concurrentes se serializan en el candado de fila del UPDATE y devuelven
/// SIEMPRE valores consecutivos. La defensa final de la unicidad de la referencia es de todos
/// modos el índice único <c>(OrganizationId, Reference)</c> de <c>Incidents</c>.
/// </para>
/// <para>
/// <see cref="Version"/> es el token de concurrencia optimista (patrón
/// <c>RefreshToken.Version</c> de 003) para cualquier mutación FUTURA por change tracker (p. ej.
/// una corrección administrativa del contador): el UPDATE atómico lo incrementa por sí mismo y
/// no pasa por el token — es una sentencia, no un read-modify-write.
/// </para>
/// </remarks>
public sealed class ReferenceCounterRecord
{
    /// <summary>Organización propietaria del contador (clave primaria: una fila por tenant).</summary>
    public Guid OrganizationId { get; private set; }

    /// <summary>Número de la última referencia emitida (0 nunca se persiste: fila ausente = 0).</summary>
    public int LastNumber { get; private set; }

    /// <summary>Token de concurrencia optimista (patrón <c>RefreshToken.Version</c> de 003).</summary>
    public int Version { get; private set; }

    private ReferenceCounterRecord() { } // EF Core

    private ReferenceCounterRecord(Guid organizationId)
    {
        OrganizationId = organizationId;
        LastNumber = 1; // la materialización del contador ya RESERVA el número 1 (primer incidente)
        Version = 1;
    }

    /// <summary>
    /// Crea la fila inicial del tenant con <see cref="LastNumber"/> = 1: el upsert del contador
    /// (primer incidente del tenant) ya devuelve el número RESERVADO, no el último emitido.
    /// </summary>
    public static ReferenceCounterRecord CreateInitial(Guid organizationId) => new(organizationId);
}
