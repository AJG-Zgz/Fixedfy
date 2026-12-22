using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Contador de referencias por tenant (spec 006, D1; implementa el puerto exacto
/// <see cref="IReferenceCounter"/>). El incremento es <b>atómico</b> y <b>portable dual-BD</b>
/// (Postgres/SQL Server/Sqlite) SIN SQL crudo:
/// </summary>
/// <remarks>
/// <para>
/// <b>Estrategia portable (ratificada — doc del puerto, plan 006 §8)</b>:
/// </para>
/// <list type="number">
/// <item>
/// <see cref="IReferenceCounter.TryIncrementAsync"/> abre la transacción EXPLÍCITA del contexto
/// scoped si no existe ninguna (idempotente); el commit lo hace el caso de uso por la puerta
/// del UoW (spec 016, D2/T2: <c>CreateIncidentCommand</c> → <see cref="IUnitOfWork.CommitAsync"/>) —
/// el incremento y el insert del incidente participan de la MISMA transacción (D1: si el save
/// revienta, el incremento se deshace).
/// </item>
/// <item>
/// Fila EXISTENTE: UNA sentencia <c>ExecuteUpdate</c> de EF (<c>UPDATE … SET LastNumber =
/// LastNumber + 1</c>, SQL parametrizado y citado que cada proveedor traduce — sin
/// <c>ExecuteSqlRaw</c> ni sintaxis de motor, AGENTS §4; <c>OUTPUT</c>/<c>RETURNING</c>
/// quedan descartados por no ser portable). Dos transacciones concurrentes se serializan en el
/// candado de fila del UPDATE (Postgres y SQL Server: la segunda BLOQUEA hasta que la primera
/// confirma, y entonces incrementa el valor YA confirmado) ⇒ valores SIEMPRE consecutivos. El
/// valor RESULTANTE se lee con una re-lectura dentro de la MISMA transacción (read-your-own-
/// writes en ambos motores), sin dependencia de mecanismos de motor.
/// </item>
/// <item>
/// Fila INEXISTENTE (tenant sin incidencias): upsert — se materializa con
/// <see cref="ReferenceCounterRecord.CreateInitial"/> (<see cref="ReferenceCounterRecord.LastNumber"/>
/// = 1, el número YA RESERVADO del primer incidente) dentro de la misma transacción. Si dos
/// creaciones del «primer incidente» corren a la vez, la perdedora recibe la violación de la PK
/// (<see cref="UniqueViolationDetection"/>, patrón de 003/005): se deshace la transacción
/// completa (Postgres la deja en estado abortado: rollback OBLIGATORIO) y se devuelve
/// <see langword="null"/> — señal de conflicto de concurrencia para que el caso de uso
/// REINTEENTE (máx. 3, presupuesto compartido con el índice único); el reintento reentra por el
/// camino del UPDATE y bloquea ordenadamente tras el commit del ganador.
/// </item>
/// </list>
/// <para>
/// El <see cref="ReferenceCounterRecord.Version"/> del token optimista NO se usa como árbitro
/// del incremento (el UPDATE de una sentencia es atómico por sí mismo): la versión se lleva por
/// la misma sentencia y el token queda para mutaciones futuras por change tracker.
/// <see langword="null"/> SOLO se devuelve ante ese conflicto real de primera creación —
/// jamás como señal de error silencioso; cualquier otro fallo de persistencia se propaga.
/// </para>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: el filtro global de la convención (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) y el parámetro explícito
/// <paramref name="organizationId"/> son las dos barreras; sin <c>IgnoreQueryFilters</c>.
/// </para>
/// <para>
/// <b>Contrato de coincidencia en ESCRITURA (D4 de spec 016, hallazgo DB-002/BE-201)</b>: el
/// parámetro <paramref name="organizationId"/> SIEMPRE es el tenant autenticado (el Api lo
/// deriva del JWT). El filtro global de lectura gobierna el UPDATE pero NINGÚN INSERT — antes
/// de la spec 016, un montaje donde el tenant del contexto NO coincidía con el parámetro
/// pliegaba el UPDATE a cero filas y el upsert materializaba IGUALMENTE la fila ajena (brecha
/// DB-002: «0 filas» era tratado como «ausente» sin distinguir «por filtro» de «por fila
/// ausente»). La implementación ahora VERIFICA al entrar la coincidencia contexto↔parámetro y
/// FALLA de forma explícita (<see cref="TenantWriteViolationException"/>, fail-closed) cuando
/// difiere: el servicio no recrea contadores de un tenant que el contexto no reclama. Una vez
/// verificada la coincidencia, «0 filas» del UPDATE solo puede significar «fila ausente»
/// (tenant sin incidencias) y legítimamente deriva en el upsert.
/// </para>
/// <para>
/// <b>Límite documentado</b>: si el caso de uso reserva número y aborta SIN confirmar el commit
/// (solo posible con el contador corrupto, <c>Reference.*</c>), la transacción queda abierta
/// hasta el dispose del contexto scoped, que la deshace — nunca queda un número consumido sin
/// incidente.
/// </para>
/// </remarks>
public sealed class EfReferenceCounter(FixedfyDbContext dbContext) : IReferenceCounter
{
    /// <summary>
    /// Último número emitido del tenant, o <c>0</c> si no hay fila (SOLO lectura: sin
    /// upsert ni incremento — guarda de forma de la creación, contrato del puerto).
    /// </summary>
    public async Task<int> GetLastNumberAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        Guid organization = organizationId;

        var lastNumber = await dbContext.ReferenceCounters
            .AsNoTracking()
            .Where(counter => counter.OrganizationId == organization)
            .Select(counter => (int?)counter.LastNumber)
            .FirstOrDefaultAsync(cancellationToken);

        return lastNumber ?? 0;
    }

    /// <inheritdoc />
    public async Task<int?> TryIncrementAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        Guid organization = organizationId;

        // Contrato de coincidencia D4 (DB-002, spec 016): el tenant del contexto DEBE ser el
        // parámetro. Sin esta verificación, un montaje cross-tenant pliega el UPDATE a «0
        // filas» y el upsert posterior INSERTA la fila ajena (el filtro global no gobierna
        // INSERTs): fail-closed, nada se crea.
        EnsureContextTenantMatches(organization);

        // 1) Transacción compartida con el insert del incidente (idempotente: el commit lo hace
        //    el caso de uso por la puerta del UoW — spec 016, D2/T2 —, ver remarks de la clase).
        //    La coincidencia contexto↔parámetro ya fue verificada arriba.
        if (dbContext.Database.CurrentTransaction is null)
        {
            await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        // 2) UPDATE atómico de una sentencia (ExecuteUpdate de EF, portable — ver remarks).
        //    Con el filtro global enraizado en el tenant del contexto Y la verificación de
        //    coincidencia ya realizada, «0 filas» significa EXCLUSIVAMENTE «fila ausente»
        //    (tenant sin incidencias) — jamás «excluida por filtro».
        var affected = await dbContext.ReferenceCounters
            .Where(counter => counter.OrganizationId == organization)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(counter => counter.LastNumber, counter => counter.LastNumber + 1)
                    .SetProperty(counter => counter.Version, counter => counter.Version + 1),
                cancellationToken);

        if (affected == 1)
        {
            // Valor RESULTANTE, leído dentro de la MISMA transacción (read-your-own-writes);
            // la fila acaba de ser incrementada: Single es seguro.
            var lastNumber = await dbContext.ReferenceCounters
                .AsNoTracking()
                .Where(counter => counter.OrganizationId == organization)
                .Select(counter => counter.LastNumber)
                .SingleAsync(cancellationToken);

            return lastNumber;
        }

        // 3) Upsert: fila inexistente (tenant sin incidencias) → materializar con LastNumber = 1
        //    (el número ya RESERVADO del primer incidente, contrato del puerto). El INSERT solo
        //    procede tras la verificación de coincidencia contexto↔parámetro (D4): si difieren
        //    no se llega aquí — nada se crea para una organización que el contexto no reclama.
        try
        {
            dbContext.ReferenceCounters.Add(ReferenceCounterRecord.CreateInitial(organization));
            await dbContext.SaveChangesAsync(cancellationToken);
            return 1;
        }
        catch (DbUpdateException exception) when (UniqueViolationDetection.IsUniqueViolation(exception))
        {
            // Carrera de la primera creación: la transacción ganadora ya creó la fila. La
            // transacción se deshace COMPLETA (Postgres queda en estado abortado: rollback
            // obligatorio) y se devuelve null = conflicto de concurrencia → el caso de uso
            // reintenta (el UPDATE del reintento bloquea tras el commit del ganador).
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
                "Incremento del contador de referencias rechazado (fail-closed): el tenant del " +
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
        foreach (var entry in dbContext.ChangeTracker.Entries<ReferenceCounterRecord>()
                     .Where(tracked => tracked.State == EntityState.Added))
        {
            entry.State = EntityState.Detached;
        }
    }
}
