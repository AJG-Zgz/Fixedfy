using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Repositorio del agregado <see cref="Incident"/> (raíz del ticketing, spec 006). Patrón de
/// <see cref="ICategoryRepository"/> de 005: ninguna implementación expone <c>DbContext</c> a
/// Application (AGENTS §2) y el guardado vacía el MISMO contexto scoped compartido por todos los
/// repos de la petición. Sin detalles EF/LINQ de motor: la implementación vive en Infrastructure
/// (T3, tarea <c>AddIncidents</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §3/§15)</b>: TODOS los métodos exigen
/// <paramref name="organizationId"/> y solo alcanzan filas de ESA organización. Un incidente de
/// otro tenant es indistinguible de uno inexistente (ambos devuelven <c>null</c> / no cuentan /
/// no aparecen) — sin oráculo de existencia cross-tenant (US-2/US-3). El filtro global EF
/// (convención de 003) es la primera barrera; el parámetro es la segunda: las implementaciones NO
/// usan <c>IgnoreQueryFilters</c>.
/// </para>
/// <para>
/// <b>Boundary transaccional</b> (patrón de 005): cada caso de uso ejecuta EXACTAMENTE UN
/// <see cref="SaveChangesAsync"/> al final; <see cref="AddAsync"/> solo pone en cola (change
/// tracker). Para la creación, el incremento del contador
/// (<see cref="IReferenceCounter.TryIncrementAsync"/>) y el insert DEBEN participar de la MISMA
/// transacción de base de datos (D1: la fila del contador y el índice único son el árbitro
/// conjunto de la unicidad) — T3 lo garantiza con el contexto compartido o transacción explícita
/// que decida.
/// </para>
/// <para>
/// <b>Unicidad de la referencia (D1, regla 2)</b>: el árbitro final ante carreras es el índice
/// único <c>(OrganizationId, Reference)</c>; ante violación durante el guardado, la
/// implementación traduce la excepción nativa del motor a
/// <see cref="ReferenceConflictException"/> (jamás un 500 crudo) para que el handler de creación
/// reintente con un nuevo número del contador (máx. 3) o devuelva
/// <c>Incident.ReferenceConflict</c>.
/// </para>
/// <para>
/// <b>Sin promesa de orden</b> en <see cref="ListPagedAsync"/>: el ORDEN de presentación lo fija
/// Application (<c>CreatedAt</c> DESC para la lista US-2), determinista e independiente de
/// collations del motor (dual-BD).
/// </para>
/// </remarks>
public interface IIncidentRepository
{
    /// <summary>
    /// Lookup por id DENTRO de la organización (null si no existe o es de otro tenant; US-3
    /// uniforme). Sin hijos (el agregado no tiene entidades hijas en 006).
    /// </summary>
    Task<Incident?> GetAsync(IncidentId incidentId, OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>Total de incidentes del tenant (base del total <c>X-Total-Count</c> de la lista US-2).</summary>
    Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Página de incidentes del tenant (US-2). <paramref name="page"/> y <paramref name="pageSize"/>
    /// llegan YA validados (1..N, pageSize ≤100 — validador FluentValidation). Sin promesa de
    /// orden: Application ordena por <c>CreatedAt</c> DESC (más nuevas primero).
    /// </summary>
    Task<IReadOnlyList<Incident>> ListPagedAsync(OrganizationId organizationId, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Pone en cola la creación (commit con <see cref="SaveChangesAsync"/>).</summary>
    Task AddAsync(Incident incident, CancellationToken cancellationToken = default);

    /// <summary>
    /// Único commit del caso de uso (misma transacción que el incremento del contador, ver
    /// remarks). Ante violación del índice único <c>(OrganizationId, Reference)</c> lanza
    /// <see cref="ReferenceConflictException"/> sin persistir nada (transacción completa, incluido
    /// el incremento del contador, se descarta).
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Violación del índice único <c>(OrganizationId, Reference)</c> de la tabla de incidentes
/// durante el guardado (D1). La traducción desde <c>DbUpdateException</c> vive en Infrastructure
/// (T3, test dual-BD); Application solo captura este tipo para reintentar la creación con un
/// NUEVO número del contador (el incremento también se deshizo con la transacción) y, agotados
/// los reintentos, devolver <c>Incident.ReferenceConflict</c>.
/// </summary>
public sealed class ReferenceConflictException : Exception
{
    public ReferenceConflictException(Exception innerException)
        : base("An incident with the same Reference already exists for the organization (unique index violation)", innerException)
    {
    }
}
