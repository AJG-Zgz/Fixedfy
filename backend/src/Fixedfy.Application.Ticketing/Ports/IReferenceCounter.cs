using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Contador de referencias por tenant (<c>ReferenceCounter</c>, spec 006 D1). Puerto de
/// Application: la implementación atómica vive en Infrastructure (T3). El árbol de referencias
/// <c>INC-NNNNNN</c> lo genera Domain (<see cref="Reference.Next"/>) a partir del valor que este
/// puerto devuelve; la unicidad REAL la arbitra el índice único
/// <c>(OrganizationId, Reference)</c> junto a <see cref="IIncidentRepository.SaveChangesAsync"/>
/// (misma transacción), que traduce la carrera a <see cref="ReferenceConflictException"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant</b>: TODOS los métodos exigen <paramref name="organizationId"/> y
/// solo afectan a la fila de ESA organización (misma doble barrera del patrón de repos: filtro
/// global EF + parámetro, sin <c>IgnoreQueryFilters</c>).
/// </para>
/// <para>
/// <b>Atomicidad (D1, plan §8)</b>: <see cref="TryIncrementAsync"/> se implementa como UNA
/// sentencia <c>UPDATE ReferenceCounters SET LastNumber = LastNumber + 1 WHERE OrganizationId =
/// @org</c> leyendo el valor RESULTANTE (<c>OUTPUT</c>/<c>RETURNING</c> según motor), de modo
/// que dos incrementos concurrentes devuelven SIEMPRE valores consecutivos distintos. Si la fila
/// del contador no existe todavía (tenant sin incidencias), la implementación la materializa
/// como parte del incremento atómico (upsert) y devuelve 1. El incremento participa de la MISMA
/// transacción que el insert del incidente: si el guardado revienta
/// (<see cref="ReferenceConflictException"/>), el incremento se deshace con ella.
/// </para>
/// <para>
/// <b>Conflicto de concurrencia optimista</b>: si T3 implementa además una marca de versión
/// (rowversion, patrón <c>RefreshToken.Version</c> de 003) y la fila cambió bajo el lector, el
/// método devuelve <see langword="null"/> (señal, no excepción) y el caso de uso reintenta
/// releyendo/incrementando de nuevo.
/// </para>
/// </remarks>
public interface IReferenceCounter
{
    /// <summary>
    /// Último número emitido para el tenant (<c>LastNumber</c>), o <c>0</c> si el tenant no tiene
    /// todavía fila de contador (no hay incidencias). SOLO lectura: no incrementa ni materializa
    /// la fila — sirve para la guarda de forma de la creación (referencia provisional) y para
    /// presentaciones; el incremento real es <see cref="TryIncrementAsync"/>.
    /// </summary>
    Task<int> GetLastNumberAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Incremento atómico del contador del tenant (ver remarks de la interfaz). Es el ÚNICO
    /// camino por el que la creación consume número.
    /// </summary>
    /// <param name="organizationId">Organización propietaria del contador (del contexto autenticado).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>
    /// El NÚMERO RESERVADO para la creación en curso: el nuevo valor de <c>LastNumber</c> tras el
    /// incremento (1 para el primer incidente del tenant), o <see langword="null"/> si la fila
    /// cambió bajo el lector (conflicto de concurrencia optimista): el caso de uso debe
    /// REINTENTAR (máx. 3) en lugar de fallar. El dominio genera la referencia a partir del
    /// ÚLTIMO número emitido (<see cref="Reference.Next"/> suma 1 sobre su argumento), de modo
    /// que con un número reservado N la base es N-1 (la primera creación: Next(0) →
    /// <c>INC-000001</c>).
    /// </returns>
    Task<int?> TryIncrementAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);
}
