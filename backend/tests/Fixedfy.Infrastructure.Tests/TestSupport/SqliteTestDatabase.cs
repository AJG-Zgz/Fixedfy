using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.TestSupport;

/// <summary>
/// BD SQLite en memoria para tests de repositorios/lectores (patrón de
/// <c>IdentityInfrastructureTests</c>): UNA conexión abierta compartida por varios contextos —
/// imprescindible para simular la carrera de concurrencia optimista (dos contextos sobre la
/// MISMA BD). El esquema se crea una vez con <c>EnsureCreated</c>.
/// </summary>
internal sealed class SqliteTestDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    private SqliteTestDatabase(SqliteConnection connection)
    {
        _connection = connection;
    }

    public static SqliteTestDatabase Create()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        return new SqliteTestDatabase(connection);
    }

    /// <summary>Contexto nuevo sobre la MISMA BD (con el <c>ITenantContext</c> que el test
    /// decida; por defecto sin tenant — lo que activa el filtro global "cero filas").</summary>
    public FixedfyDbContext CreateContext(Fixedfy.Application.Ports.ITenantContext? tenantContext = null)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(_connection)
            .Options;

        var context = new FixedfyDbContext(options, tenantContext ?? NullTenantContext.Instance);
        context.Database.EnsureCreated();
        return context;
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>Reloj fijo para tests de repositorios (AGENTS §4: reloj inyectable).</summary>
internal sealed class FixedTestClock(DateTimeOffset now)
    : Fixedfy.Domain.Abstractions.IDateTimeProvider,
        Fixedfy.Application.Ports.IDateTimeProvider
{
    public DateTimeOffset UtcNow { get; } = now;
}
