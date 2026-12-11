using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Convención de aislamiento por organización (delta <c>multi-tenant-foundation</c>, "Filtrado
/// automático por organización"; AGENTS.md §3 y §15): toda entidad del modelo que declare una
/// propiedad <c>OrganizationId</c> de tipo <see cref="Guid"/> o <see cref="Nullable{T}"/> recibe,
/// por reflexión sobre el modelo y sin configuración por-entidad:
/// <list type="bullet">
/// <item>query filter global por el tenant del contexto activo y</item>
/// <item>índice mono-columna sobre <c>OrganizationId</c>.</item>
/// </list>
/// La propiedad puede ser <see cref="Guid"/>/<see cref="Guid?"/> directa o un value object con
/// conversión a <c>Guid</c> (spec 003: <c>Membership.OrganizationId</c> es el VO
/// <see cref="Fixedfy.Domain.Identity.ValueObjects.OrganizationId"/>; el tipo proveedor manda).
/// Las entidades sin esa propiedad (p. ej. <c>Organization</c>, la propia entidad tenant, o
/// compartidas) quedan intactas.
/// </summary>
/// <remarks>
/// <para>
/// Contrato del filtro según si la columna de tenant es nullable o no (ver <see cref="BuildTenantFilter"/>):
/// </para>
/// <list type="bullet">
/// <item>
/// Columna <b>no nullable</b>: <c>e.OrganizationId == context.CurrentTenantId</c>. Con
/// <c>CurrentTenantId == null</c> la comparación nullificada (<see cref="Nullable{T}"/> ==) no
/// coincide con ningún valor: sin contexto de tenant resuelto las consultas no devuelven NADA,
/// nunca "todo". Verificado empíricamente en EF 8: <c>WHERE FALSE</c> (Npgsql), <c>WHERE 0 = 1</c>
/// (SQL Server) y <c>WHERE 0</c> (Sqlite).
/// </item>
/// <item>
/// Columna <b>nullable</b> (<c>Guid? OrganizationId</c>): <c>e.OrganizationId != null &amp;&amp;
/// e.OrganizationId == context.CurrentTenantId</c>. La guarda <c>IS NOT NULL</c> NO es opcional
/// (hallazgo CR-P1 del informe OWASP 10.2): sin ella EF expande la igualdad a
/// <c>(col = @p) OR (col IS NULL AND @p IS NULL)</c> y, con contexto nulo, el SQL emitido era
/// <c>WHERE col IS NULL</c> — un camino sin tenant devolvía las filas huérfanas de TODAS las
/// organizaciones. Es el comportamiento por defecto de <c>NullTenantContext</c> hasta que la
/// tarea 3.5 derive el tenant del JWT en Api.
/// </item>
/// </list>
/// <para>
/// Filas huérfanas (contrato fijado aquí, input para specs/003): una fila con
/// <c>OrganizationId IS NULL</c> no pertenece a ninguna organización y por tanto nunca es visible a
/// través de una entidad sujeta a esta convención. Si se necesitara una tabla compartida o
/// global-es, se modelará como entidad SIN propiedad <c>OrganizationId</c> (queda fuera de la
/// convención), jamás como <c>OrganizationId</c> nullable con valor <c>null</c>.
/// </para>
/// <para>
/// Límites honestos (AGENTS.md §15: el filtro global no es la única defensa): <c>IgnoreQueryFilters</c>
/// queda prohibido para código de feature (auditado con datos reales en spec 003), los índices se
/// materializarán cuando existan migraciones (P1: sin tablas en esta fase), y si una configuración
/// explícita <c>HasQueryFilter</c> ya definió filtro para la entidad, esta convención NO lo pisa.
/// </para>
/// </remarks>
public static class TenantModelConvention
{
    /// <summary>Nombre de propiedad que activa la convención de tenant.</summary>
    public const string OrganizationIdPropertyName = "OrganizationId";

    private static readonly PropertyInfo CurrentTenantIdProperty =
        typeof(FixedfyDbContext).GetProperty(nameof(FixedfyDbContext.CurrentTenantId))
            ?? throw new InvalidOperationException(
                "FixedfyDbContext debe exponer CurrentTenantId para la convención de tenant.");

    /// <summary>
    /// Aplica la convención a todas las entidades del modelo ya registradas.
    /// </summary>
    /// <param name="modelBuilder">Constructor de modelo en <c>OnModelCreating</c>.</param>
    /// <param name="context">
    /// Contexto raíz del filtro. Se captura la <i>instancia</i> porque EF reevalúa por instancia
    /// de contexto los member access enraizados en él; así el modelo cacheado no congela un tenant.
    /// </param>
    public static void Apply(ModelBuilder modelBuilder, FixedfyDbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            // Las entidades poseídas se filtran a través de su dueño; un filtro propio no es válido.
            if (entityType.FindOwnership() is not null)
            {
                continue;
            }

            var organizationId = entityType.FindProperty(OrganizationIdPropertyName);
            if (organizationId is null || !IsTenantProperty(organizationId))
            {
                continue;
            }

            var builder = modelBuilder.Entity(entityType.ClrType);

            // HasIndex tiene semántica get-or-create: si una configuración ya definió el índice,
            // esta llamada no duplica.
            builder.HasIndex(OrganizationIdPropertyName);

            // Una configuración explícita de filtro (p. ej. clave compuesta tenant+id en spec 003)
            // tiene prioridad: la convención no pisa un filtro existente.
            if (entityType.GetQueryFilter() is null)
            {
                builder.HasQueryFilter(BuildTenantFilter(entityType.ClrType, organizationId, context));
            }
        }
    }

    private static bool IsTenantKeyType(Type type) => type == typeof(Guid) || type == typeof(Guid?);

    /// <summary>
    /// ¿Es la propiedad una clave de tenant comparable con <see cref="FixedfyDbContext.CurrentTenantId"/>?
    /// Vale el <see cref="Guid"/>/<see cref="Guid?"/> directo o un value object cuya conversión
    /// declarada (spec 003: <c>Membership.OrganizationId</c>) produce <see cref="Guid"/> como tipo
    /// proveedor. La comparación del filtro se emite en espacio de proveedor vía
    /// <see cref="Expression.Convert"/> (mismo patrón probado que las comparaciones de VOs en
    /// repositorios, p. ej. <c>(string)user.Email</c> en el seed de 002).
    /// </summary>
    private static bool IsTenantProperty(IReadOnlyProperty property)
        => IsTenantKeyType(property.ClrType) ||
           property.GetValueConverter()?.ProviderClrType == typeof(Guid);

    /// <summary>
    /// Construye el predicado de aislamiento para una entidad con <c>OrganizationId</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Columna <b>no nullable</b> (<see cref="Guid"/>): <c>(Guid?)e.OrganizationId == context.CurrentTenantId</c>.
    /// Con <c>CurrentTenantId == null</c> la comparación es falsable de forma constante y EF pliega a
    /// <c>WHERE FALSE</c> (Npgsql), <c>WHERE 0 = 1</c> (SQL Server) o <c>WHERE 0</c> (Sqlite): cero filas.
    /// </para>
    /// <para>
    /// Columna <b>nullable</b> (<see cref="Nullable{T}"/>): <c>e.OrganizationId != null &amp;&amp;
    /// e.OrganizationId == context.CurrentTenantId</c>. La guarda explícita es obligatoria (CR-P1): sin
    /// ella, la semántica null de EF expande <c>col = @p</c> a
    /// <c>(col = @p) OR (col IS NULL AND @p IS NULL)</c> y, cuando el contexto no tiene tenant
    /// (<c>@p IS NULL</c>), el SQL resultante es <c>WHERE col IS NULL</c> — es decir, el camino
    /// sin-tenant leería todas las filas huérfanas de todas las organizaciones. Con la guarda, la
    /// conjunción <c>col IS NOT NULL</c> neutraliza esa rama sea cual sea el valor del parámetro.
    /// </para>
    /// <para>
    /// Decisión de contrato sobre huérfanos: una fila con <c>OrganizationId IS NULL</c> no pertenece a
    /// ninguna organización y, por tanto, <b>jamás</b> puede ser devuelta por una entidad sujeta a la
    /// convención. Si una spec necesitara datos compartidos/global-es, la entidad debe modelarse SIN
    /// propiedad <c>OrganizationId</c> (así queda fuera de la convención), nunca con <c>OrganizationId
    /// null</c>. Anotado como input para specs/003.
    /// </para>
    /// </remarks>
    private static LambdaExpression BuildTenantFilter(Type clrType, IReadOnlyProperty property, FixedfyDbContext context)
    {
        var parameter = Expression.Parameter(clrType, "e");

        var organizationId = Expression.Property(parameter, OrganizationIdPropertyName);
        var contextRoot = Expression.Constant(context, context.GetType());
        var currentTenantId = Expression.Property(contextRoot, CurrentTenantIdProperty);

        // El branch se decide por NULLABILIDAD de la columna (contrato CR-P1): las no nullable
        // usan la igualdad nullificada; las nullable llevan la guarda IS NOT NULL.
        if (!property.IsNullable)
        {
            // Comparación nullificada: con CurrentTenantId == null, `x = NULL` no iguala a ningún
            // valor ⇒ cero filas (documentado; jamás "todas").
            // Para propiedades con VO convertido (Membership.OrganizationId): primer Convert al
            // tipo proveedor (operador implícito del VO) y después el lift a nullable, de modo que
            // EF emite la comparación en espacio de proveedor contra el valor del contexto.
            Expression providerValue = organizationId.Type == typeof(Guid)
                ? organizationId
                : Expression.Convert(organizationId, typeof(Guid));

            return Expression.Lambda(
                Expression.Equal(Expression.Convert(providerValue, typeof(Guid?)), currentTenantId),
                parameter);
        }

        // Columna nullable: primero la guarda `IS NOT NULL` (excluye huérfanos de forma estructural,
        // independiente del valor del parámetro) y después la igualdad por tenant.
        var hasOrganization = Expression.NotEqual(organizationId, Expression.Constant(null, typeof(Guid?)));
        var belongsToCurrentTenant = Expression.Equal(organizationId, currentTenantId);

        return Expression.Lambda(
            Expression.AndAlso(hasOrganization, belongsToCurrentTenant),
            parameter);
    }
}
