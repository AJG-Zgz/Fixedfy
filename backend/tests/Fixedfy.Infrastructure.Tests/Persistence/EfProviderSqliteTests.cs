using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 3.4, hueco de contrato (delta <c>data-platform</c>, "Selección de proveedor por
/// configuración"): <c>Sqlite</c> queda admitido por el selector <b>solo en Development/Test</b> y
/// rechazado en Production, aplicando el mismo modelo/convenciones de tenant que los motores
/// soportados. Todo offline: construcción de modelo, compilación de SQL y resolución DI; jamás se
/// abre conexión (<c>Data Source=:memory:</c> solo se pasa como texto de opciones).
/// </summary>
public sealed class EfProviderSqliteTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // Diseño puro: nunca se conecta (ni siquiera es un fichero en el repositorio).
    private const string SqliteDesignConnectionString = "Data Source=:memory:";
    private const string PostgresDesignConnectionString = "Host=localhost;Database=fixedfy_sqlite_tests";
    private const string SqliteProviderName = "Microsoft.EntityFrameworkCore.Sqlite";

    [Fact]
    public void EfProvider_SqliteInDevelopment_BuildsSameConventions()
    {
        // (1) Selector: Sqlite admitido cuando el entorno es Development (vía configuration).
        using (var provider = BuildSelectorProvider(environmentName: null, configuredEnvironment: "Development"))
        using (var scope = provider.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            Assert.Equal(SqliteProviderName, context.Database.ProviderName);
        }

        // (2) Selector: también con el entorno explícito autoritativo (fuente que pasará Api en 3.5).
        using (var provider = BuildSelectorProvider(environmentName: "Development", configuredEnvironment: null))
        using (var scope = provider.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            Assert.Equal(SqliteProviderName, context.Database.ProviderName);
        }

        // (3) Convenciones idénticas entre motores: misma descripción de modelo (entidades,
        // expresión de filtro, índices) bajo Sqlite y bajo Postgres.
        using var sqlite = CreateProbeContext(useSqlite: true);
        using var postgres = CreateProbeContext(useSqlite: false);

        Assert.Equal(SqliteProviderName, sqlite.Database.ProviderName);
        Assert.Equal(DescribeModel(postgres), DescribeModel(sqlite));

        var row = sqlite.Model.FindEntityType(typeof(SyntheticRow));
        Assert.NotNull(row);

        var filter = row.GetQueryFilter();
        Assert.NotNull(filter);

        var predicate = (Func<SyntheticRow, bool>)filter.Compile();
        Assert.True(predicate(new SyntheticRow { OrganizationId = TenantA }));

        Assert.Contains(
            row.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == nameof(SyntheticRow.OrganizationId));

        // SQL compilado bajo Sqlite: WHERE por tenant con el valor del contexto activo.
        var sql = sqlite.Set<SyntheticRow>().ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EfProvider_SqliteInProduction_IsRejected()
    {
        // (a) Entorno explícito (fuente autoritativa que Api pasará en la tarea 3.5).
        AssertSqliteRejectedInProduction(environmentName: "Production", configuredEnvironment: null);

        // (b) Hosts sin parámetro: fallback a configuration["environment"].
        AssertSqliteRejectedInProduction(environmentName: null, configuredEnvironment: "Production");

        // (c) Conflicto: el entorno explícito manda aunque la configuración diga Development.
        AssertSqliteRejectedInProduction(environmentName: "Production", configuredEnvironment: "Development");
    }

    private static void AssertSqliteRejectedInProduction(string? environmentName, string? configuredEnvironment)
    {
        using var provider = BuildSelectorProvider(environmentName, configuredEnvironment);
        using var scope = provider.CreateScope();

        // La resolución de DbContext dispara la acción de opciones diferida: debe negar Sqlite
        // con mensaje claro. .NET 8 puede envolver el fallo de resolución: se desenuelve la causa.
        var thrown = Assert.ThrowsAny<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<FixedfyDbContext>());

        Exception root = thrown;
        while (root.InnerException is not null)
        {
            root = root.InnerException;
        }

        Assert.Contains("Sqlite", root.Message, StringComparison.Ordinal);
        Assert.Contains("Production", root.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider BuildSelectorProvider(string? environmentName, string? configuredEnvironment)
    {
        var values = new Dictionary<string, string?>
        {
            ["Database:Provider"] = DatabaseProviders.Sqlite,
            ["ConnectionStrings:Database"] = SqliteDesignConnectionString,
            ["Storage:Provider"] = "Local",
        };

        if (configuredEnvironment is not null)
        {
            values["environment"] = configuredEnvironment;
        }

        var services = new ServiceCollection();
        services.AddFixedfyInfrastructure(new DictionaryConfiguration(values), environmentName: environmentName);
        return services.BuildServiceProvider();
    }

    private static ProbeContext CreateProbeContext(bool useSqlite)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>();

        if (useSqlite)
        {
            options.UseSqlite(SqliteDesignConnectionString);
        }
        else
        {
            options.UseNpgsql(PostgresDesignConnectionString);
        }

        // Modelo aislado por instancia: los asserts leen la expresión cruda del filtro.
        options.ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKeyFactory>();

        return new ProbeContext(options.Options, new FakeTenantContext(TenantA));
    }

    private static string DescribeModel(DbContext context) => string.Join(
        ";",
        context.Model
            .GetEntityTypes()
            .OrderBy(entityType => entityType.Name, StringComparer.Ordinal)
            .Select(entityType => string.Join(
                " | ",
                entityType.Name,
                entityType.GetQueryFilter()?.ToString() ?? "<sin-filtro>",
                string.Join(
                    "+",
                    entityType.GetIndexes()
                        .SelectMany(index => index.Properties)
                        .Select(property => property.Name)
                        .OrderBy(name => name, StringComparer.Ordinal)))));

    /// <summary>
    /// Contexto con entidades sintéticas (P1: sin tablas de negocio) que registra sus entidades
    /// antes de que la convención de <see cref="FixedfyDbContext"/> recorra el modelo.
    /// </summary>
    private sealed class ProbeContext(DbContextOptions<FixedfyDbContext> options, ITenantContext tenantContext)
        : FixedfyDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SyntheticRow>();
            modelBuilder.Entity<SharedRow>();
            base.OnModelCreating(modelBuilder);
        }
    }

    private sealed class PerInstanceModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (context.GetType(), context, designTime);
    }

    private sealed record SyntheticRow
    {
        public Guid Id { get; init; }

        public Guid OrganizationId { get; init; }
    }

    private sealed record SharedRow
    {
        public Guid Id { get; init; }
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    /// <summary>
    /// <c>IConfiguration</c> en memoria mínima: el paquete de construcción
    /// (<c>Microsoft.Extensions.Configuration</c>, con <c>ConfigurationBuilder</c>) no fluye
    /// transitivamente a Infrastructure.Tests y solo Abstractions/Primitives están disponibles.
    /// Cubre exactamente lo que consume la composición: indexador, <c>GetSection</c> (usado por
    /// <c>GetConnectionString</c>) y token de recarga vacío.
    /// </summary>
    private sealed class DictionaryConfiguration : IConfiguration
    {
        private readonly Dictionary<string, string?> _values;

        public DictionaryConfiguration(IReadOnlyDictionary<string, string?> values)
            => _values = new Dictionary<string, string?>(
                values.ToDictionary(pair => pair.Key, pair => pair.Value),
                StringComparer.OrdinalIgnoreCase);

        public string? this[string key]
        {
            get => _values.TryGetValue(key, out var value) ? value : null;
            set => throw new NotSupportedException("Config de prueba: solo lectura.");
        }

        public IEnumerable<IConfigurationSection> GetChildren()
            => _values.Keys.Select(key => (IConfigurationSection)new Section(this, key)).ToList();

        public IChangeToken GetReloadToken() => new CancellationChangeToken(default);

        public IConfigurationSection GetSection(string key) => new Section(this, key);

        private sealed class Section : IConfigurationSection
        {
            private readonly DictionaryConfiguration _root;

            public Section(DictionaryConfiguration root, string path)
            {
                _root = root;
                Path = path;
                Key = path[(path.LastIndexOf(':') + 1)..];
            }

            public string Key { get; }

            public string Path { get; }

            public string? Value
            {
                get => _root[Path];
                set => throw new NotSupportedException("Config de prueba: solo lectura.");
            }

            public string? this[string name]
            {
                get => _root[$"{Path}:{name}"];
                set => throw new NotSupportedException("Config de prueba: solo lectura.");
            }

            public IEnumerable<IConfigurationSection> GetChildren()
                => _root._values.Keys
                    .Where(key => key.StartsWith($"{Path}:", StringComparison.OrdinalIgnoreCase))
                    .Where(key => !key[(Path.Length + 1)..].Contains(':', StringComparison.Ordinal))
                    .Select(key => (IConfigurationSection)new Section(_root, key))
                    .ToList();

            public IChangeToken GetReloadToken() => new CancellationChangeToken(default);

            public IConfigurationSection GetSection(string key) => new Section(_root, $"{Path}:{key}");
        }
    }
}
