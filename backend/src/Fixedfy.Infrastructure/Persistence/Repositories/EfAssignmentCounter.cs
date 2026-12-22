using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Contador ATÓMICO del round-robin por <c>(OrganizationId, CategoryId)</c> (spec 007, D3/US-2;
/// implementa el puerto exacto <see cref="IAssignmentCounter"/>). PATRÓN del
/// <c>EfReferenceCounter</c> de 006: la implementación incrementa de forma atómica
/// (<c>ExecuteUpdate</c> + concurrency token + upsert) de modo que dos asignaciones auto
/// concurrentes de la misma categoría consumen índices DISTINTOS.
/// </summary>
/// <remarks>
/// <para>
/// <b>Estrategia portable (ratificada — doc del puerto, plan §8)</b>:
/// </para>
/// <list type="number">
/// <item>
/// <see cref="NextAsync"/> abre la transacción EXPLÍCITA del contexto scoped si no existe ninguna
/// (idempotente); el commit lo hace el caso de uso por la puerta del UoW (spec 016, D2/T2: en la
/// asignación round-robin, <c>AssignIncidentCommand</c> abre el scope con
/// <c>IUnitOfWork.BeginTransactionAsync</c> y lo confirma con
/// <c>ITransactionScope.CommitAsync</c>) — el consumo del índice y la asignación persistida
/// participan de la MISMA transacción: si el save revienta, el consumo se
/// deshace (la rotación no se desincroniza).
/// </item>
/// <item>
/// Fila EXISTENTE: UNA sentencia <c>ExecuteUpdate</c> (<c>UPDATE … SET LastNumber =
/// LastNumber + 1</c>) — dos transacciones concurrentes se serializan en el candado de fila del
/// UPDATE (Postgres y SQL Server: la segunda BLOQUEA hasta que la primera confirma, y entonces
/// incrementa el valor YA confirmado) ⇒ consumos consecutivos, índices distintos con pool ≥ 2.
/// El índice consumido es el valor ANTES de incrementar (contrato del puerto): se calcula como
/// <c>(LastNumber_resultante − 1) mod poolCount</c> releyendo dentro de la MISMA transacción
/// (read-your-own-writes en ambos motores) — el MÓDULO se aplica al LEER, de modo que el índice
/// sigue siendo válido con un pool cambiante entre peticiones.
/// </item>
/// <item>
/// Fila INEXISTENTE (categoría sin consumos): upsert — se materializa con
/// <see cref="AssignmentCounterRecord.CreateInitial"/> (<see cref="AssignmentCounterRecord.LastNumber"/>
/// = 1: el índice 0 YA RESERVADO del primer consumo) y se devuelve 0. Si dos asignaciones del
/// «primer consumo» corren a la vez, la perdedora recibe la violación de la PK compuesta
/// (<see cref="UniqueViolationDetection"/>, patrón de 003/005/006): se deshace la transacción
/// completa (Postgres la deja en estado abortado: rollback OBLIGATORIO) y la operación REINTENTA
/// por sí misma (hasta 3 intentos; el reintento reentra por el camino del UPDATE y bloquea
/// ordenadamente tras el commit del ganador). El contrato del puerto no tiene señal de «sin
/// índice», por eso el reintento es interno.
/// </item>
/// </list>
/// <para>
/// El token optimista <see cref="AssignmentCounterRecord.Version"/> NO es el árbitro del
/// incremento (el UPDATE de una sentencia es atómico por sí mismo): se lleva por la misma
/// sentencia y queda para mutaciones futuras por change tracker (patrón 006).
/// </para>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: el filtro global de la convención (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) y la clave <c>(organizationId, categoryId)</c>
/// explícita son las dos barreras; sin <c>IgnoreQueryFilters</c>. El parámetro
/// <paramref name="organizationId"/> SIEMPRE es el tenant autenticado (el Api lo deriva del
/// JWT). <b>Contrato de coincidencia en ESCRITURA (D4 de spec 016, hallazgo DB-002)</b>: el
/// filtro global gobierna el UPDATE pero NINGÚN INSERT; por eso la implementación VERIFICA al
/// entrar que el tenant del contexto coincide con el parámetro y FALLA de forma explícita
/// (<see cref="TenantWriteViolationException"/>, fail-closed) cuando difiere — jamás materializa
/// la fila del contador de una organización que el contexto no reclama (antes de esta
/// verificación, «0 filas» tras el UPDATE de un montaje cross-tenant derivaba en el upsert, que
/// sí creaba la fila ajena: exactamente la brecha DB-002). «0 filas» del UPDATE, una vez
/// verificada la coincidencia, solo puede significar «fila ausente» (categoría sin consumos)
/// y legítimamente deriva en el upsert.
/// </para>
/// <para>
/// <b>Límite documentado</b>: si el caso de uso consume índice y aborta SIN confirmar el save
/// (solo posible con un fallo posterior de la asignación), la transacción queda abierta hasta el
/// dispose del contexto scoped, que la deshace — nunca queda un índice consumido sin asignación.
/// </para>
/// </remarks>
public sealed class EfAssignmentCounter(FixedfyDbContext dbContext) : IAssignmentCounter
{
    /// <summary>Presupuesto de reintentos del upsert (mismo que el caso de uso de 006).</summary>
    private const int MaxAttempts = 3;

    public async Task<int> NextAsync(Guid organizationId, Guid categoryId, int poolCount, CancellationToken cancellationToken = default)
    {
        // Contrato del puerto: poolCount ≥ 1 SIEMPRE (el handler responde EmptyAgentPool ANTES
        // de consumir); un valor menor es un bug de llamada y se falla explícitamente.
        ArgumentOutOfRangeException.ThrowIfLessThan(poolCount, 1);

        // Contrato de coincidencia D4 (DB-002, spec 016): el tenant del contexto DEBE ser el
        // parámetro. Sin esta verificación, un montaje cross-tenant pliega el UPDATE a «0
        // filas» y el upsert posterior INSERTA la fila ajena (el filtro global no gobierna
        // INSERTs): fail-closed, nada se crea.
        EnsureContextTenantMatches(organizationId);

        for (var attempt = 1; ; attempt++)
        {
            var index = await TryNextAsync(organizationId, categoryId, poolCount, cancellationToken);

            if (index is not null)
            {
                return index.Value;
            }

            if (attempt >= MaxAttempts)
            {
                throw new InvalidOperationException(
                    $"La materialización del contador de asignación ({organizationId}, {categoryId}) " +
                    $"siguió en conflicto tras {MaxAttempts} intentos: carrera del upsert no resuelta.");
            }
        }
    }

    /// <summary>
    /// Un intento: UPDATE atómico sobre la fila existente o upsert sobre la ausente.
    /// <see langword="null"/> SOLO ante el conflicto real de la primera materialización (carrera
    /// del upsert) — señal de reintento interno, jamás de error silencioso; cualquier otro fallo
    /// de persistencia se propaga.
    /// </summary>
    private async Task<int?> TryNextAsync(Guid organizationId, Guid categoryId, int poolCount, CancellationToken cancellationToken)
    {
        // 1) Transacción compartida con el save del caso de uso (idempotente; el commit lo
        //    hace el scope/UoW del caso de uso — spec 016, D2/T2 —, ver remarks de la clase).
        //    La coincidencia contexto↔parámetro ya fue verificada en <see cref="NextAsync"/>.
        if (dbContext.Database.CurrentTransaction is null)
        {
            await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        // 2) UPDATE atómico de una sentencia (ExecuteUpdate de EF, portable — ver remarks).
        //    Con el filtro global enraizado en el tenant del contexto Y la verificación de
        //    coincidencia ya realizada, «0 filas» significa EXCLUSIVAMENTE «fila ausente»
        //    (primera asignación auto de la categoría) — jamás «excluida por filtro».
        var affected = await dbContext.AssignmentCounters
            .Where(counter => counter.OrganizationId == organizationId && counter.CategoryId == categoryId)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(counter => counter.LastNumber, counter => counter.LastNumber + 1)
                    .SetProperty(counter => counter.Version, counter => counter.Version + 1),
                cancellationToken);

        if (affected == 1)
        {
            // Índice ANTES de incrementar: re-lectura dentro de la MISMA transacción
            // (read-your-own-writes; la fila acaba de incrementarse: Single es seguro).
            var lastNumber = await dbContext.AssignmentCounters
                .AsNoTracking()
                .Where(counter => counter.OrganizationId == organizationId && counter.CategoryId == categoryId)
                .Select(counter => counter.LastNumber)
                .SingleAsync(cancellationToken);

            return (lastNumber - 1) % poolCount;
        }

        // 3) Upsert: fila inexistente (primera asignación auto de la categoría) → materializar
        //    con LastNumber = 1 (el índice 0 ya RESERVADO, contrato del puerto). El INSERT solo
        //    procede tras la verificación de coincidencia contexto↔parámetro (D4): si difieren
        //    no se llega aquí — nada se crea para una organización que el contexto no reclama.
        try
        {
            dbContext.AssignmentCounters.Add(AssignmentCounterRecord.CreateInitial(organizationId, categoryId));
            await dbContext.SaveChangesAsync(cancellationToken);
            return 0;
        }
        catch (DbUpdateException exception) when (UniqueViolationDetection.IsUniqueViolation(exception))
        {
            // Carrera de la primera materialización: la transacción ganadora ya creó la fila.
            // Rollback COMPLETO (Postgres queda en estado abortado) + desacople de la víctima;
            // NextAsync reintenta por el camino del UPDATE. En la asignación round-robin nada
            // más está staged ANTES de consumir índice (el handler consume ANTES de mutar la
            // raíz), de modo que el rollback no descarta trabajo ajeno.
            await RollbackAndDetachCounterAsync(cancellationToken);
            return null;
        }
    }

    /// <summary>
    /// Verificación D4 (DB-002, spec 016): el tenant del contexto (misma resolución que el
    /// filtro global, <see cref="FixedfyDbContext.CurrentTenantId"/>) DEBE coincidir con el
    /// parámetro. Contexto sin tenant o cross-tenant → <see cref="TenantWriteViolationException"/>
    /// ANTES de abrir transacción, tocar el UPDATE o materializar fila alguna.
    /// </summary>
    private void EnsureContextTenantMatches(Guid organizationId)
    {
        var currentTenantId = dbContext.CurrentTenantId;
        if (currentTenantId is null || currentTenantId.Value != organizationId)
        {
            throw new TenantWriteViolationException(
                "Consumo del contador de asignación rechazado (fail-closed): el tenant del " +
                $"contexto ({currentTenantId?.ToString() ?? "sin tenant"}) no coincide con la " +
                $"organización del parámetro ({organizationId}). El filtro global no gobierna " +
                "INSERTs: sin esta verificación el upsert materializaría la fila de una " +
                "organización ajena (hallazgo DB-002/BE-201).");
        }
    }

    private async Task RollbackAndDetachCounterAsync(CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is not null)
        {
            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            finally
            {
                await transaction.DisposeAsync();
            }
        }

        // La víctima del PK-race queda Added en el tracker: desacoplarla para que el reintento
        // (nueva transacción) no vuelva a insertar la fila que la transacción ganadora ya creó.
        foreach (var entry in dbContext.ChangeTracker.Entries<AssignmentCounterRecord>()
                     .Where(tracked => tracked.State == EntityState.Added))
        {
            entry.State = EntityState.Detached;
        }
    }
}
