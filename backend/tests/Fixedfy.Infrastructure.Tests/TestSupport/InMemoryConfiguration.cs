using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Fixedfy.Infrastructure.Tests.TestSupport;

/// <summary>
/// <see cref="IConfiguration"/> en memoria mínima para tests de composición (tarea 4.2). El paquete
/// de construcción (<c>Microsoft.Extensions.Configuration</c>, con <c>ConfigurationBuilder</c>) NO
/// fluye transitivamente a Infrastructure.Tests; solo Abstractions/Primitives están disponibles
/// (mismo patrón y razón que <c>EfProviderSqliteTests</c>). Cubre lo que consume la composición:
/// indexador, <c>GetSection</c> (vía <c>GetConnectionString</c>) y token de recarga vacío.
/// </summary>
internal sealed class InMemoryConfiguration : IConfiguration
{
    private readonly Dictionary<string, string?> _values;

    public InMemoryConfiguration(IReadOnlyDictionary<string, string?> values)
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
        private readonly InMemoryConfiguration _root;

        public Section(InMemoryConfiguration root, string path)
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
