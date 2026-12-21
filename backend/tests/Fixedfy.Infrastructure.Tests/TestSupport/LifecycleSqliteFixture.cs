using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.TestSupport;

/// <summary>
/// BD SQLite en memoria con la MIGRACIÓN REAL completa aplicada (no EnsureCreated): soporte
/// compartido de las baterías offline del ciclo de vida 007 (T3) — mismo patrón del
/// <c>IncidentSqliteFixture</c> privado de <c>IncidentRepositorySqliteTests</c>. Una sola
/// conexión abierta por fixture: todas los contextos comparten la MISMA BD (el spawn de
/// contextos por tenant es la barrera de aislamiento, no la conexión).
/// </summary>
public sealed class LifecycleSqliteFixture : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private bool _migrated;

    private LifecycleSqliteFixture(SqliteConnection connection) => _connection = connection;

    public static LifecycleSqliteFixture Create()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        return new LifecycleSqliteFixture(connection);
    }

    /// <summary>Contexto sobre la BD compartida, con el <c>ITenantContext</c> elegido por el
    /// test (el filtro global está enraizado por instancia — ver FixedfyDbContext).</summary>
    public FixedfyDbContext CreateContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(_connection)
            .Options;

        var context = new FixedfyDbContext(options, tenantContext);
        if (!_migrated)
        {
            context.Database.Migrate();
            _migrated = true;
        }

        return context;
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
}
