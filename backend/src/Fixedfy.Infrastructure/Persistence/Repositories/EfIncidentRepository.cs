using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="Incident"/> (spec 006, tarea T3; implementa el puerto
/// exacto <see cref="IIncidentRepository"/>). Mismo patrón que los repos de 003/005: TODOS los
/// repos comparten el <c>DbContext</c> scoped de la petición, de modo que el incremento del
/// contador (<c>EfReferenceCounter.TryIncrementAsync</c>), el staging y el
/// <see cref="SaveChangesAsync"/> final participan de la MISMA transacción (boundary
/// transaccional único, D1).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: cada método lleva el parámetro
/// <paramref name="organizationId"/> como segunda barrera junto al filtro global de la
/// convención (primera barrera, enraizado en <c>FixedfyDbContext.CurrentTenantId</c>). Las
/// consultas NO usan <c>IgnoreQueryFilters</c> (escáner H1). Un incidente de otro tenant es
/// indistinguible de uno inexistente (ambos <see langword="null"/> / no cuentan / no aparecen)
/// — sin oráculo cross-tenant (US-2/US-3).
/// </para>
/// <para>
/// <b>Árbol transaccional de la creación (D1, contrato de los puertos)</b>: el
/// <see cref="IReferenceCounter.TryIncrementAsync"/> ABRE la transacción explícita del contexto
/// scoped si no existe ninguna (idempotente) y este <see cref="SaveChangesAsync"/> la CIERRA
/// con commit (o la deshace con rollback ante fallo). Sin transacción ambiental el save es el
/// implícito de EF (flujo sin contador). Si el caso de uso aborta tras reservar número sin
/// guardar (solo posible con <c>Reference.*</c> corrupto), el dispose del contexto scoped
/// deshace la transacción abierta: nunca queda un número consumido sin incidente.
/// </para>
/// <para>
/// <b>Unicidad (regla 2)</b>: ante violación del índice único
/// <c>(OrganizationId, Reference)</c> durante el guardado, la <see cref="DbUpdateException"/> se
/// traduce a <see cref="ReferenceConflictException"/> (discriminación por índice/entidad en
/// <see cref="IncidentUniqueViolationTranslator"/>); la transacción completa — incluido el
/// incremento del contador — se deshace y las altas pendientes se desacoplan, de modo que el
/// reintento del handler (máx. 3) reserva un NUEVO número. Errores NO reconocidos se propagan
/// intactos.
/// </para>
/// </remarks>
public sealed class EfIncidentRepository(FixedfyDbContext dbContext) : IIncidentRepository
{
    public Task<Incident?> GetAsync(IncidentId incidentId, OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Incidents
            .FirstOrDefaultAsync(
                incident => incident.Id == incidentId && incident.OrganizationId == organizationId,
                cancellationToken);

    public Task<int> CountAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Incidents
            .CountAsync(incident => incident.OrganizationId == organizationId, cancellationToken);

    /// <summary>
    /// Página del tenant (US-2, fix F-01): ordena ANTES de <c>Skip</c>/<c>Take</c> por
    /// <c>Reference</c> DESC, de modo que la PERTENENCIA de página deja de depender del orden
    /// físico del motor y respeta el orden US-2 («más nuevas primero») sobre la lista completa
    /// del tenant. Application (T2) mantiene su orden defensivo en memoria
    /// (<c>CreatedAt</c> DESC + desempate ordinal por <c>Reference</c>) para la presentación
    /// DENTRO de cada página.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por qué la clave SQL es <c>Reference</c> y no <c>CreatedAt</c></b>: la paginación SQL
    /// exige un orden TOTAL estable y traducible por TODOS los motores (AGENTS §4 agnóstico).
    /// El <c>ORDER BY</c> sobre una columna <c>DateTimeOffset</c> NO es traducible por el
    /// proveedor SQLite (limitación de EF Core, evidenciada en batería offline; mismo
    /// precedente documentado en <c>EfOrganizationRepository.ListMembersAsync</c> y
    /// <c>EfRefreshTokenStore</c>) y cualquier función de fecha específica queda prohibida.
    /// <c>Reference</c> es la clave portable equivalente: (1) es ESTRICTAMENTE creciente en el
    /// orden de creación por tenant (contador atómico D1, <c>EfReferenceCounter</c>); (2) el
    /// índice único <c>(OrganizationId, Reference)</c> la convierte en orden total sin empates;
    /// (3) su formato uniforme (<c>INC-</c> + dígitos con ceros a la izquierda, longitud fija)
    /// hace que la comparación del motor con su collation por defecto produzca el MISMO orden
    /// que la ordinal usada en memoria — sin SQL crudo ni funciones de motor.
    /// </para>
    /// <para>
    /// <b>Equivalencia con el orden declarado (T2)</b>: siempre que reloj y orden de creación
    /// coinciden (un solo nodo, y todos los entornos de prueba), <c>Reference</c> DESC
    /// ≡ <c>CreatedAt</c> DESC. Con sesgo de reloj entre nodos, <c>Reference</c> DESC sigue la
    /// SECUENCIA REAL de creación (el contador), al menos tan fiel al US-2 como el reloj de
    /// pared. Si un diseño futuro exigiera que la clave SQL sea <c>CreatedAt</c>, requeriría un
    /// cambio de esquema (conversión a ticks) — decisión pendiente del orquestador, fuera del
    /// alcance mínimo de este fix.
    /// </para>
    /// <para>
    /// El índice <c>IX_Incidents_OrganizationId_CreatedAt</c> cubre el filtro del tenant; el
    /// orden puede requerir un sort del motor (aceptable a este volumen).
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Incident>> ListPagedAsync(
        OrganizationId organizationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => await dbContext.Incidents
            .Where(incident => incident.OrganizationId == organizationId)
            .OrderByDescending(incident => incident.Reference)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(Incident incident, CancellationToken cancellationToken = default)
        => await dbContext.Incidents.AddAsync(incident, cancellationToken);

    /// <summary>
    /// Único commit del caso de uso. Cierra con commit la transacción abierta por el contador
    /// (ver remarks — árbol transaccional). Ante violación del índice único de referencias lanza
    /// <see cref="ReferenceConflictException"/> tras deshacer la transacción completa; ante
    /// cualquier otro fallo de persistencia deshace también la transacción ambiental (higiene:
    /// el contexto scoped no queda con una transacción a medio abrir) y propaga la original.
    /// </summary>
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // Desacople de altas pendientes SOLO si el conflicto es de unicidad (patrón de 005);
            // cualquier otro error sube con el change tracker intacto.
            var translated = IncidentUniqueViolationTranslator.TryTranslate(dbContext, exception);

            await RollbackAmbientTransactionAsync(cancellationToken);

            if (translated)
            {
                throw new ReferenceConflictException(exception);
            }

            throw;
        }

        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            await transaction.DisposeAsync();
        }
    }

    private async Task RollbackAmbientTransactionAsync(CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            await transaction.DisposeAsync();
        }
    }
}
