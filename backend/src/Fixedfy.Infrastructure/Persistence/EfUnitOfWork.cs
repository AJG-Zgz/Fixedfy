using Fixedfy.Application.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Implementación EF del puerto <see cref="IUnitOfWork"/> (spec 016, D2/D3; T2): el COMMIT del
/// caso de uso es la operación <see cref="EfUnitOfWork.CommitAsync"/> sobre el
/// <see cref="FixedfyDbContext"/> SCOPED compartido por todos los repos de la petición — el
/// mismo boundary transaccional que ya usaban el staging y los contadores (006/007) — y la ruta
/// transaccional explícita es <see cref="BeginTransactionAsync"/> + <see cref="ITransactionScope"/>,
/// cuya transacción participan los participantes de infraestructura que abren transacción
/// ambiente de forma idempotente (contadores de referencias/round-robin, guards de 007/017 vía
/// <c>ExecuteUpdate</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Commit normal</b>: delega el vaciado en el pipeline compartido
/// <see cref="TicketingSavePipeline.SaveChangesAsync"/> (estampado de hijas de la raíz del
/// Ticketing + <c>SaveChanges</c> con el <see cref="TenantWriteInterceptor"/> de D4 en el
/// camino + traducción de unicidad + commit de la transacción ambiente abierta por otra pieza,
/// p. ej. <c>EfReferenceCounter.TryIncrementAsync</c> de 006). El dispose del UoW NUNCA
/// confirma (D2).
/// </para>
/// <para>
/// <b>Guard de fail-closed del commit normal</b>: si existe un <see cref="ITransactionScope"/>
/// abierto por <see cref="BeginTransactionAsync"/> y todavía SIN consumir (ni commit ni
/// rollback), <see cref="CommitAsync"/> FALLA con <see cref="InvalidOperationException"/> — la
/// transacción explícita pertenece a su scope y jamás se confirma por la puerta normal
/// (defensa contra el bug de «abrir transacción y confirmar por el otro canal»; D2/remarks del
/// puerto).
/// </para>
/// <para>
/// <b>BeginTransactionAsync</b>: abre la transacción del contexto y devuelve su scope. FALLA si
/// ya existe un scope abierto de ESTA instancia (un caso de uso tiene UNA ventana) o si el
/// contexto ya tiene una transacción ambiente abierta por otra pieza (el scope es la ÚNICA
/// autoridad transaccional de la ruta explícita; el contador encuentra la transacción ya
/// abierta y es no-op, nunca al revés). Scoped como el contexto: el estado del scope abierto es
/// por-petición (sin estado compartido entre peticiones).
/// </para>
/// <para>
/// <b>Sin magia de dispose (D2)</b>: el dispose de un scope sin consumir DESHACE la transacción
/// subjacente (semántica estándar de rollback al abandonar el <c>await using</c>); consumido
/// (commit o rollback explícitos), el dispose es no-op. El dispose JAMÁS confirma.
/// </para>
/// </remarks>
public sealed class EfUnitOfWork(FixedfyDbContext dbContext) : IUnitOfWork
{
    private EfTransactionScope? _openScope;

    /// <inheritdoc />
    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_openScope is not null)
        {
            throw new InvalidOperationException(
                "CommitAsync (flavor normal) falló: existe un ITransactionScope abierto por " +
                "BeginTransactionAsync y sin consumir (ni commit ni rollback). La transacción " +
                "explícita pertenece a su scope: confírmala con ITransactionScope.CommitAsync o " +
                "deshazla con RollbackAsync/dispose (spec 016, D2).");
        }

        // Pipeline compartido del Ticketing (D3): estampado de hijas + save con el interceptor
        // de tenant (D4) + traducción de unicidad + commit de la transacción ambiente si otra
        // pieza (contador) la abrió.
        return TicketingSavePipeline.SaveChangesAsync(dbContext, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ITransactionScope> BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (_openScope is not null)
        {
            throw new InvalidOperationException(
                "BeginTransactionAsync falló: ya existe un ITransactionScope abierto en esta " +
                "instancia del UnitOfWork (scoped por petición). Cada caso de uso tiene UNA " +
                "ventana transaccional — consuma el scope actual (CommitAsync/RollbackAsync) " +
                "antes de abrir otro (spec 016, D2).");
        }

        if (dbContext.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException(
                "BeginTransactionAsync falló: el contexto ya tiene una transacción ambiente " +
                "abierta por otra pieza de infraestructura. La ruta transaccional explícita " +
                "exige que el scope sea QUIEN abre la transacción; los participantes que abren " +
                "transacción ambiente de forma idempotente (contadores) la encuentran ya abierta " +
                "y no la duplican (spec 016, D2/US-3).");
        }

        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var scope = new EfTransactionScope(this, transaction);
        _openScope = scope;
        return scope;
    }

    private void NotifyScopeConsumed(EfTransactionScope scope)
    {
        if (ReferenceEquals(_openScope, scope))
        {
            _openScope = null;
        }
    }

    /// <summary>
    /// Ventana transaccional explícita sobre la transacción del contexto scoped. El commit y el
    /// rollback consumen el scope (una sola vez); el dispose sin consumir deshace (jamás
    /// confirma — D2).
    /// </summary>
    private sealed class EfTransactionScope(EfUnitOfWork owner, IDbContextTransaction transaction) : ITransactionScope
    {
        private bool _consumed;

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfConsumed(nameof(CommitAsync));

            try
            {
                await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                await transaction.DisposeAsync();
                MarkConsumed();
            }
        }

        public async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfConsumed(nameof(RollbackAsync));

            try
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            finally
            {
                await transaction.DisposeAsync();
                MarkConsumed();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_consumed)
            {
                return; // ya consumido (commit o rollback): el dispose es no-op (D2)
            }

            // Dispose sin consumir = ABANDONO del caso de uso: rollback de la transacción
            // subjacente (DisposeAsync de una transacción no confirmada deshace; se hace
            // explícito para que la semántica no dependa del proveedor) y el scope queda
            // consumido. El dispose JAMÁS confirma (D2).
            _consumed = true;
            owner.NotifyScopeConsumed(this);
            await transaction.DisposeAsync();
        }

        private void MarkConsumed()
        {
            _consumed = true;
            owner.NotifyScopeConsumed(this);
        }

        private void ThrowIfConsumed(string operation)
        {
            if (_consumed)
            {
                throw new InvalidOperationException(
                    $"ITransactionScope.{operation} falló: el scope ya fue consumido (commit o " +
                    "rollback). Un caso de uso consume su ventana transaccional UNA sola vez " +
                    "(spec 016, D2).");
            }
        }
    }
}
