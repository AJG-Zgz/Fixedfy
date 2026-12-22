using Fixedfy.Application.Persistence;

namespace Fixedfy.Application.Notification.Tests.Support;

/// <summary>
/// UnitOfWork FALSO (copia del patrón de <c>Fixedfy.Application.Ticketing.Tests/Support</c>,
/// spec 016 T1): REGISTRA las llamadas y DELEGA el commit en los callbacks suministrados — en
/// los tests, el <c>SaveChangesAsync</c> del repositorio en memoria, de modo que la semántica
/// commit (cola staged → confirmado) sigue EXACTA: el handler persiste por el UoW.
/// </summary>
public sealed class FakeUnitOfWork(params Func<CancellationToken, Task>[] onCommit) : IUnitOfWork
{
    /// <summary>Llamadas a <see cref="CommitAsync"/> (el commit NORMAL del caso de uso).</summary>
    public int CommitCalls { get; private set; }

    /// <summary>Llamadas a <see cref="BeginTransactionAsync"/> (rutas transaccionales explícitas).</summary>
    public int BeginTransactionCalls { get; private set; }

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
        return Task.FromResult<ITransactionScope>(new FakeTransactionScope());
    }
}

/// <summary>
/// Scope transaccional FALSO (graba commit/rollback/dispose). Los consumidores de Notification
/// NO abren rutas transaccionales explícitas (solo stage + commit), así que ningún test debería
/// verlo usado; existe para completar el contrato del puerto.
/// </summary>
public sealed class FakeTransactionScope : ITransactionScope
{
    public int CommitCalls { get; private set; }

    public int RollbackCalls { get; private set; }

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
