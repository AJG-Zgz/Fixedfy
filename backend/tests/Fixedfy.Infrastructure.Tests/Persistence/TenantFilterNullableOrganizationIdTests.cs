using System.Linq.Expressions;
using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit.Abstractions;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// CR-P1 (hallazgo del informe OWASP 10.2, ASVS V10.2 / A01): la convención de tenant trataba
/// igual una columna <see cref="Guid"/> que una <see cref="Nullable{T}"/> <c>Guid? OrganizationId</c>.
/// Con columna NULLABLE y contexto sin tenant, la comparación nullificada de EF se expande a
/// <c>(col = @p) OR (col IS NULL AND @p IS NULL)</c>: la segunda rama SÍ coincide con filas
/// huérfanas (<c>OrganizationId IS NULL</c>) de CUALQUIER organización, de modo que un camino sin
/// contexto de tenant leería datos que no pertenecen a nadie y que jamás deberían ser visibles.
/// </summary>
/// <remarks>
/// <para>
/// Contrato verificado (matriz columna nullable|no nullable × tenant presente|nulo ×
/// Postgres|SqlServer|Sqlite): (1) ninguna fila con <c>OrganizationId IS NULL</c> es visible nunca,
/// con o sin contexto; (2) sin contexto no es visible ninguna fila, de ningún tenant; (3) con
/// contexto solo es visible el propio tenant. Todo offline: construcción de modelo y compilación a
/// SQL; jamás se abre conexión ni se consulta una base de datos real.
/// </para>
/// <para>
/// Validación funcional con datos reales (filas huérfanas insertadas + consulta ejecutada en
/// Postgres y SQL Server) queda registrada como PRUEBA PENDIENTE de entorno de integración
/// (spec 003 / Testcontainers). Aquí se verifica el predicado compilado —la semántica LINQ que la
/// traducción SQL debe preservar— y la forma del SQL generado en cada motor.
/// </para>
/// </remarks>
public sealed class TenantFilterNullableOrganizationIdTests(ITestOutputHelper output)
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadenas de diseño puro: sin credenciales y jamás usadas para conectar.
    private const string PostgresDesignConnectionString = "Host=localhost;Database=fixedfy_conv_nullable";
    private const string SqlServerDesignConnectionString = "Server=localhost;Database=fixedfy_conv_nullable";
    private const string SqliteDesignConnectionString = "Data Source=:memory:";

    [Theory]
    [InlineData("postgres", "not-nullable", "tenant-null")]
    [InlineData("postgres", "not-nullable", "tenant-present")]
    [InlineData("postgres", "nullable", "tenant-null")]
    [InlineData("postgres", "nullable", "tenant-present")]
    [InlineData("sqlserver", "not-nullable", "tenant-null")]
    [InlineData("sqlserver", "not-nullable", "tenant-present")]
    [InlineData("sqlserver", "nullable", "tenant-null")]
    [InlineData("sqlserver", "nullable", "tenant-present")]
    [InlineData("sqlite", "not-nullable", "tenant-null")]
    [InlineData("sqlite", "not-nullable", "tenant-present")]
    [InlineData("sqlite", "nullable", "tenant-null")]
    [InlineData("sqlite", "nullable", "tenant-present")]
    public void TenantFilter_Matrix_NoOrphansNoForeignRowsNoDataWithoutContext(
        string providerName,
        string nullabilityName,
        string tenantStateName)
    {
        var provider = ParseProvider(providerName);
        var nullability = ParseNullability(nullabilityName);
        var tenantState = ParseTenantState(tenantStateName);

        var tenant = tenantState == TenantState.Present ? TenantA : (Guid?)null;
        var label = $"{provider} | {nullability} | tenant={(tenantState == TenantState.Present ? "A" : "null")}";

        using var context = CreateContext(provider, new FakeTenantContext(tenant));

        if (nullability == ColumnNullability.Nullable)
        {
            var entityType = context.Model.FindEntityType(typeof(NullableOrganizationRow));
            Assert.NotNull(entityType);
            var filter = entityType.GetQueryFilter();
            Assert.NotNull(filter);
            var predicate = (Func<NullableOrganizationRow, bool>)filter.Compile();

            // Evidencia: SQL capturado antes de cualquier aserción (se ve incluso en fase roja).
            var sql = context.Set<NullableOrganizationRow>().ToQueryString();
            output.WriteLine($"SQL [{label}]: {sql}");

            // (1) Filas huérfanas: jamás visibles, con o sin contexto de tenant.
            Assert.True(
                !predicate(new NullableOrganizationRow { OrganizationId = null }),
                $"{label}: el predicado admite una fila con OrganizationId NULL. SQL capturado: {sql}");

            // (2) Con contexto solo ve sus filas; sin contexto no ve ninguna.
            Assert.True(
                predicate(new NullableOrganizationRow { OrganizationId = tenant ?? Guid.Empty })
                    == (tenant is not null),
                $"{label}: el predicado no coincide exactamente con el tenant del contexto activo. SQL capturado: {sql}");

            // (3) Nunca filas de otra organización.
            Assert.True(
                !predicate(new NullableOrganizationRow { OrganizationId = TenantB }),
                $"{label}: el predicado admite filas de otra organización (B). SQL capturado: {sql}");

            AssertWhereCannotMatchNullOrganizationRows(sql, nameof(NullableOrganizationRow.OrganizationId), label);
        }
        else
        {
            var entityType = context.Model.FindEntityType(typeof(RequiredOrganizationRow));
            Assert.NotNull(entityType);
            var filter = entityType.GetQueryFilter();
            Assert.NotNull(filter);
            var predicate = (Func<RequiredOrganizationRow, bool>)filter.Compile();

            var sql = context.Set<RequiredOrganizationRow>().ToQueryString();
            output.WriteLine($"SQL [{label}]: {sql}");

            Assert.True(
                !predicate(new RequiredOrganizationRow { OrganizationId = Guid.Empty }),
                $"{label}: el predicado admite filas con OrganizationId vacío. SQL capturado: {sql}");
            Assert.True(
                predicate(new RequiredOrganizationRow { OrganizationId = tenant ?? Guid.Empty })
                    == (tenant is not null),
                $"{label}: el predicado no coincide exactamente con el tenant del contexto activo. SQL capturado: {sql}");
            Assert.True(
                !predicate(new RequiredOrganizationRow { OrganizationId = TenantB }),
                $"{label}: el predicado admite filas de otra organización (B). SQL capturado: {sql}");

            // Regresión de la forma ya cubierta: columna no nullable + sin contexto ⇒ CERO filas.
            if (tenantState == TenantState.Null)
            {
                Assert.True(
                    IsFalsePredicate(sql),
                    $"{label}: se esperaba un WHERE plegado a falso y el SQL capturado es: {sql}");
            }
            else
            {
                Assert.True(
                    sql.Contains(nameof(RequiredOrganizationRow.OrganizationId), StringComparison.Ordinal),
                    $"{label}: el WHERE no filtra por OrganizationId: {sql}");
            }
        }
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("sqlserver")]
    [InlineData("sqlite")]
    public void TenantFilter_NullableColumn_NullTenantContext_NeverMatchesOrphanRows(string providerName)
    {
        var provider = ParseProvider(providerName);
        using var context = CreateContext(provider, NullTenantContext.Instance);

        var entityType = context.Model.FindEntityType(typeof(NullableOrganizationRow));
        Assert.NotNull(entityType);
        var filter = entityType.GetQueryFilter();
        Assert.NotNull(filter);

        // Semántica del predicado compilado (lo que la traducción SQL debe preservar): sin contexto
        // no puede coincidir NINGUNA fila, tampoco una huérfana con OrganizationId NULL.
        var predicate = (Func<NullableOrganizationRow, bool>)filter.Compile();

        var sql = context.Set<NullableOrganizationRow>().ToQueryString();
        output.WriteLine($"SQL [{provider} | nullable | tenant=null]: {sql}");

        Assert.True(
            !predicate(new NullableOrganizationRow { OrganizationId = null }),
            $"{provider}: con contexto nulo el filtro coincide con una fila huérfana (OrganizationId " +
            "NULL) ⇒ el camino sin tenant leería filas sin organización de TODAS las organizaciones. " +
            $"SQL capturado: {sql}");
        Assert.True(
            !predicate(new NullableOrganizationRow { OrganizationId = TenantA }),
            $"{provider}: con contexto nulo el filtro coincide con filas del tenant A. SQL capturado: {sql}");

        AssertWhereCannotMatchNullOrganizationRows(sql, nameof(NullableOrganizationRow.OrganizationId), provider.ToString());
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("sqlserver")]
    [InlineData("sqlite")]
    public void TenantFilter_NullableColumn_WithTenantContext_KeepsOwnRowsAndHidesOrphans(string providerName)
    {
        var provider = ParseProvider(providerName);
        using var context = CreateContext(provider, new FakeTenantContext(TenantA));

        var entityType = context.Model.FindEntityType(typeof(NullableOrganizationRow));
        Assert.NotNull(entityType);
        var filter = entityType.GetQueryFilter();
        Assert.NotNull(filter);

        var predicate = (Func<NullableOrganizationRow, bool>)filter.Compile();

        var sql = context.Set<NullableOrganizationRow>().ToQueryString();
        output.WriteLine($"SQL [{provider} | nullable | tenant=A]: {sql}");

        Assert.True(
            predicate(new NullableOrganizationRow { OrganizationId = TenantA }),
            $"{provider}: con contexto del tenant A el filtro no admite sus propias filas. SQL capturado: {sql}");
        Assert.True(
            !predicate(new NullableOrganizationRow { OrganizationId = null }),
            $"{provider}: el filtro admite filas huérfanas (OrganizationId NULL). SQL capturado: {sql}");
        Assert.True(
            !predicate(new NullableOrganizationRow { OrganizationId = TenantB }),
            $"{provider}: el filtro admite filas de otra organización (B). SQL capturado: {sql}");

        AssertWhereCannotMatchNullOrganizationRows(sql, nameof(NullableOrganizationRow.OrganizationId), provider.ToString());

        // El índice de aislamiento también aplica a la columna nullable.
        Assert.Contains(
            entityType.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == nameof(NullableOrganizationRow.OrganizationId));
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("sqlserver")]
    [InlineData("sqlite")]
    public void TenantFilter_NullableColumn_SharedModelCache_FilterReEvaluatedPerContextInstance(string providerName)
    {
        var provider = ParseProvider(providerName);

        // Modo producción: cache de modelo por tipo (sin IModelCacheKeyFactory de test). El modelo se
        // construye con el contexto A y AUN ASÍ cada instancia de contexto reevalúa su propio tenant.
        using var contextA = CreateContext(provider, new FakeTenantContext(TenantA), isolateModel: false);
        var sqlA = contextA.Set<NullableOrganizationRow>().ToQueryString();
        output.WriteLine($"SQL [{provider} | nullable | modelo compartido | A]: {sqlA}");
        Assert.True(
            sqlA.Contains(TenantA.ToString(), StringComparison.OrdinalIgnoreCase),
            $"{provider}: el modelo compartido congeló el tenant. SQL capturado: {sqlA}");
        AssertWhereCannotMatchNullOrganizationRows(sqlA, nameof(NullableOrganizationRow.OrganizationId), $"{provider} | compartido | A");

        using var contextB = CreateContext(provider, new FakeTenantContext(TenantB), isolateModel: false);
        var sqlB = contextB.Set<NullableOrganizationRow>().ToQueryString();
        output.WriteLine($"SQL [{provider} | nullable | modelo compartido | B]: {sqlB}");
        Assert.True(
            sqlB.Contains(TenantB.ToString(), StringComparison.OrdinalIgnoreCase)
                && !sqlB.Contains(TenantA.ToString(), StringComparison.OrdinalIgnoreCase),
            $"{provider}: con modelo compartido B no ve solo lo suyo. SQL capturado: {sqlB}");
        AssertWhereCannotMatchNullOrganizationRows(sqlB, nameof(NullableOrganizationRow.OrganizationId), $"{provider} | compartido | B");

        // Y el camino sin contexto, sobre el MISMO modelo cacheado, tampoco puede devolver filas:
        // EF pliega a falso (no a `col IS NULL`, que sería la fuga CR-P1).
        using var contextNull = CreateContext(provider, NullTenantContext.Instance, isolateModel: false);
        var sqlNull = contextNull.Set<NullableOrganizationRow>().ToQueryString();
        output.WriteLine($"SQL [{provider} | nullable | modelo compartido | tenant=null]: {sqlNull}");
        Assert.True(
            IsFalsePredicate(sqlNull),
            $"{provider}: con modelo compartido y contexto nulo el WHERE puede devolver filas. SQL capturado: {sqlNull}");
    }

    /// <summary>
    /// Contrato de la forma del predicado (independiente del motor): columna nullable ⇒ conjunción
    /// con guarda <c>OrganizationId != null</c> explícita; columna no nullable ⇒ igualdad simple, que
    /// es la forma ya verificada (pliegue a <c>WHERE FALSE</c>).
    /// </summary>
    [Fact]
    public void TenantFilter_Convention_NullableColumn_PredicateHasExplicitNullGuard()
    {
        using var context = CreateContext(EfProvider.Postgres, new FakeTenantContext(TenantA));

        var nullableEntityType = context.Model.FindEntityType(typeof(NullableOrganizationRow));
        Assert.NotNull(nullableEntityType);
        var nullableFilter = nullableEntityType.GetQueryFilter();
        Assert.NotNull(nullableFilter);

        Assert.Equal(ExpressionType.AndAlso, nullableFilter.Body.NodeType);
        var conjunction = (BinaryExpression)nullableFilter.Body;

        Assert.Equal(ExpressionType.NotEqual, conjunction.Left.NodeType);
        var guard = (BinaryExpression)conjunction.Left;
        var guardedMember = UnwrapConvert(guard.Left);
        Assert.Equal(ExpressionType.MemberAccess, guardedMember.NodeType);
        Assert.Equal(
            TenantModelConvention.OrganizationIdPropertyName,
            ((MemberExpression)guardedMember).Member.Name);
        Assert.Equal(ExpressionType.Constant, guard.Right.NodeType);
        Assert.Null(((ConstantExpression)guard.Right).Value);

        Assert.Equal(ExpressionType.Equal, conjunction.Right.NodeType);

        // Columna no nullable: sigue siendo la igualdad simple ya cubierta (no se le añade guarda).
        var requiredEntityType = context.Model.FindEntityType(typeof(RequiredOrganizationRow));
        Assert.NotNull(requiredEntityType);
        var requiredFilter = requiredEntityType.GetQueryFilter();
        Assert.NotNull(requiredFilter);
        Assert.Equal(ExpressionType.Equal, requiredFilter.Body.NodeType);
    }

    /// <summary>
    /// Un <c>WHERE</c> es seguro frente a filas huérfanas si (a) se pliega a un predicado falsamente
    /// constante —cero filas— o (b) contiene, como conjunción de NIVEL SUPERIOR, la exigencia
    /// <c>OrganizationId IS NOT NULL</c>. En el caso (b) la expansión de semántica null de EF
    /// (<c>OR (col IS NULL AND @p IS NULL)</c>) queda neutralizada por esa conjunción, de modo que
    /// ninguna fila con <c>OrganizationId IS NULL</c> puede coincidir sea cual sea el valor del
    /// parámetro de tenant.
    /// </summary>
    private void AssertWhereCannotMatchNullOrganizationRows(string sql, string columnName, string label)
    {
        var body = WhereBody(sql);
        Assert.True(
            body.Length > 0,
            $"{label}: el SQL compilado no tiene WHERE, es decir no filtra por tenant. SQL capturado: {sql}");

        if (IsFalsePredicateBody(body))
        {
            return;
        }

        var guarded = SplitTopLevelConjuncts(body)
            .Any(conjunct => conjunct.EndsWith($"{columnName} IS NOT NULL", StringComparison.OrdinalIgnoreCase)
                             || conjunct.EndsWith($".{columnName} IS NOT NULL", StringComparison.OrdinalIgnoreCase));

        Assert.True(
            guarded,
            $"{label}: el WHERE puede coincidir con filas con {columnName} NULL (no exige a nivel " +
            $"superior que la columna sea NOT NULL). SQL capturado: {sql}");
    }

    /// <summary>Texto normalizado de la cláusula WHERE (primera aparición; basta para estas consultas).</summary>
    private static string WhereBody(string sql)
    {
        var normalized = Normalize(sql);
        var index = normalized.IndexOf("WHERE ", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? string.Empty : normalized[(index + "WHERE ".Length)..].Trim();
    }

    private static bool IsFalsePredicateBody(string body) =>
        body.Equals("FALSE", StringComparison.OrdinalIgnoreCase)
        || body.Equals("0", StringComparison.OrdinalIgnoreCase)
        || body.Equals("0 = 1", StringComparison.OrdinalIgnoreCase)
        || body.Equals("1 = 0", StringComparison.OrdinalIgnoreCase)
        || body.Equals("CAST(1 AS bit) = 0", StringComparison.OrdinalIgnoreCase)
        || body.Equals("CAST(0 AS bit)", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("FALSE AND", StringComparison.OrdinalIgnoreCase);

    private static Expression UnwrapConvert(Expression expression) =>
        expression.NodeType == ExpressionType.Convert || expression.NodeType == ExpressionType.ConvertChecked
            ? ((UnaryExpression)expression).Operand
            : expression;

    private static bool IsFalsePredicate(string sql) => IsFalsePredicateBody(WhereBody(sql));

    /// <summary>
    /// Divide el predicado en conjunciones de nivel superior (respeta paréntesis), para exigir que
    /// la guarda <c>IS NOT NULL</c> no quede oculta dentro de una disyunción.
    /// </summary>
    private static IReadOnlyList<string> SplitTopLevelConjuncts(string body)
    {
        const string separator = " AND ";
        var conjuncts = new List<string>();
        var depth = 0;
        var start = 0;

        for (var i = 0; i < body.Length; i++)
        {
            var current = body[i];
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                depth--;
            }
            else if (depth == 0 && StartsWithAt(body, i, separator))
            {
                conjuncts.Add(TrimOuterParentheses(body[start..i]));
                i += separator.Length - 1;
                start = i + 1;
            }
        }

        conjuncts.Add(TrimOuterParentheses(body[start..]));
        return conjuncts;
    }

    private static bool StartsWithAt(string text, int index, string fragment) =>
        index + fragment.Length <= text.Length && string.CompareOrdinal(text, index, fragment, 0, fragment.Length) == 0;

    private static string TrimOuterParentheses(string value)
    {
        var trimmed = value.Trim();
        while (trimmed.Length > 2 && trimmed[0] == '(' && trimmed[^1] == ')' && WrapsWholeExpression(trimmed))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    private static bool WrapsWholeExpression(string value)
    {
        var depth = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '(')
            {
                depth++;
            }
            else if (value[i] == ')')
            {
                depth--;
                if (depth == 0 && i < value.Length - 1)
                {
                    return false;
                }
            }
        }

        return depth == 0;
    }

    /// <summary>
    /// Normaliza para comparar: elimina delimitadores de identificadores por motor
    /// (<c>"</c>, <c>[</c>, <c>]</c>, backtick) y colapsa espacios y saltos de línea.
    /// </summary>
    private static string Normalize(string sql) => string.Join(
        ' ',
        sql
            .Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace("[", string.Empty, StringComparison.Ordinal)
            .Replace("]", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace(Environment.NewLine, " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static EfProvider ParseProvider(string value) => value switch
    {
        "postgres" => EfProvider.Postgres,
        "sqlserver" => EfProvider.SqlServer,
        "sqlite" => EfProvider.Sqlite,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Proveedor de prueba desconocido."),
    };

    private static ColumnNullability ParseNullability(string value) => value switch
    {
        "nullable" => ColumnNullability.Nullable,
        "not-nullable" => ColumnNullability.NotNullable,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Forma de columna desconocida."),
    };

    private static TenantState ParseTenantState(string value) => value switch
    {
        "tenant-null" => TenantState.Null,
        "tenant-present" => TenantState.Present,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Estado de tenant desconocido."),
    };

    private static NullableProbeContext CreateContext(
        EfProvider provider,
        ITenantContext tenantContext,
        bool isolateModel = true)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>();

        // Solo model building / compilación de consultas: ninguna cadena apunta a un servidor real.
        switch (provider)
        {
            case EfProvider.Postgres:
                options.UseNpgsql(PostgresDesignConnectionString);
                break;
            case EfProvider.SqlServer:
                options.UseSqlServer(SqlServerDesignConnectionString);
                break;
            case EfProvider.Sqlite:
                options.UseSqlite(SqliteDesignConnectionString);
                break;
        }

        // Modelo aislado por instancia: los asserts leen la expresión cruda del filtro. El modo
        // producción (cache por tipo) se cubre con isolateModel: false.
        if (isolateModel)
        {
            options.ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKeyFactory>();
        }

        return new NullableProbeContext(options.Options, tenantContext);
    }

    /// <summary>
    /// Contexto de prueba con las dos entidades sintéticas de la matriz (P1 de specs/001: sin
    /// tablas de negocio reales en esta fase).
    /// </summary>
    private sealed class NullableProbeContext(DbContextOptions<FixedfyDbContext> options, ITenantContext tenantContext)
        : FixedfyDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NullableOrganizationRow>();
            modelBuilder.Entity<RequiredOrganizationRow>();
            base.OnModelCreating(modelBuilder);
        }
    }

    private sealed class PerInstanceModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (context.GetType(), context, designTime);
    }

    /// <summary>Entidad sintética con la columna de tenant NULLABLE (el caso del hallazgo CR-P1).</summary>
    private sealed record NullableOrganizationRow
    {
        public Guid Id { get; init; }

        public Guid? OrganizationId { get; init; }
    }

    /// <summary>Entidad sintética con la columna de tenant NO nullable (no regresión de la forma ya cubierta).</summary>
    private sealed record RequiredOrganizationRow
    {
        public Guid Id { get; init; }

        public Guid OrganizationId { get; init; }
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private enum EfProvider
    {
        Postgres,
        SqlServer,
        Sqlite,
    }

    private enum ColumnNullability
    {
        NotNullable,
        Nullable,
    }

    private enum TenantState
    {
        Null,
        Present,
    }
}
