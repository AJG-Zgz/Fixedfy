using Fixedfy.Application.Persistence;

namespace Fixedfy.Application.Ticketing.Tests.Support;

/// <summary>
/// UnitOfWork FALSO (puerto <see cref="IUnitOfWork"/>, spec 016 T1): REGISTRA las llamadas para
/// que los tests aserten el commit del caso de uso sobre el UoW (y no sobre el repositorio).
/// <para>
/// <b>Delegación del commit</b>: <see cref="CommitAsync"/> invoca los callbacks suministrados en
/// el constructor — en los tests, el <c>SaveChangesAsync</c> del repositorio en memoria, de modo
/// que la semántica de commit simulada del fake (cola staged → confirmado, simulación de índice
/// único con sus excepciones de conflicto, ganchos de carrera) sigue EXACTA: el handler persiste
/// por el UoW y las filas llegan al almacén confirmado igual que antes de la migración.
/// </para>
/// <para>
/// <see cref="BeginTransactionAsync"/> devuelve un <see cref="FakeTransactionScope"/> grabador
/// (commit/rollback/dispose) SIN tocar los callbacks: la ruta transaccional explícita no pasa
/// por el save del repositorio (el commit del scope es la transacción compartida, no un
/// SaveChanges — contrato del puerto, D2).
/// </para>
/// </summary>
public sealed class FakeUnitOfWork(params Func<CancellationToken, Task>[] onCommit) : IUnitOfWork
{
    /// <summary>Llamadas a <see cref="CommitAsync"/> (el commit NORMAL del caso de uso).</summary>
    public int CommitCalls { get; private set; }

    /// <summary>Llamadas a <see cref="BeginTransactionAsync"/> (rutas transaccionales explícitas).</summary>
    public int BeginTransactionCalls { get; private set; }

    /// <summary>Scopes creados por <see cref="BeginTransactionAsync"/>, en orden.</summary>
    public IReadOnlyList<FakeTransactionScope> Transactions => _transactions;

    private readonly List<FakeTransactionScope> _transactions = [];

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        CommitCalls++;

        foreach (var commit in onCommit)
        {
            await commit(cancellationToken);
        }
    }

    public Task<ITransactionScope> BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        BeginTransactionCalls++;
        var scope = new FakeTransactionScope();
        _transactions.Add(scope);
        return Task.FromResult<ITransactionScope>(scope);
    }
}

/// <summary>
/// Scope transaccional FALSO (<see cref="ITransactionScope"/>): graba commit/rollback/dispose
/// para asertar la ruta transaccional explícita (el round-robin de 007 commitea el scope;
/// los fallos posteriores al Begin hacen rollback — spec 016, US-3).
/// </summary>
public sealed class FakeTransactionScope : ITransactionScope
{
    /// <summary>Llamadas a <see cref="CommitAsync"/> del scope.</summary>
    public int CommitCalls { get; private set; }

    /// <summary>Llamadas a <see cref="RollbackAsync"/> del scope.</summary>
    public int RollbackCalls { get; private set; }

    /// <summary>Dispose consumido (el <c>await using</c> del handler siempre dispone).</summary>
    public bool Disposed { get; private set; }

    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        CommitCalls++;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        RollbackCalls++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
