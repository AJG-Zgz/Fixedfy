using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Convención de aislamiento por organización (delta <c>multi-tenant-foundation</c>, "Filtrado
/// automático por organización"; AGENTS.md §3 y §15): toda entidad del modelo que declare una
/// propiedad <c>OrganizationId</c> de tipo <see cref="Guid"/> o <see cref="Nullable{T}"/> recibe,
/// por reflexión sobre el modelo y sin configuración por-entidad:
/// <list type="bullet">
/// <item>query filter global equivalente a <c>e.OrganizationId == context.CurrentTenantId</c>, y</item>
/// <item>índice mono-columna sobre <c>OrganizationId</c>.</item>
/// </list>
/// Las entidades sin esa propiedad (p. ej. de tenancy o compartidas) quedan intactas.
/// </summary>
/// <remarks>
/// <para>
/// Con <c>CurrentTenantId == null</c> la comparación nullificada (<see cref="Nullable{T}"/> ==) no
/// coincide con ningún valor: sin contexto de tenant resuelto las consultas no devuelven NADA,
/// nunca "todo". Verificado empíricamente: EF 8+Npgsql pliega ese caso a <c>WHERE FALSE</c> en el
/// SQL compilado. Es el comportamiento por defecto de <c>NullTenantContext</c> hasta que la
/// tarea 3.5 derive el tenant del JWT en Api.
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
            if (organizationId is null || !IsTenantKeyType(organizationId.ClrType))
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
                builder.HasQueryFilter(BuildTenantFilter(entityType.ClrType, context));
            }
        }
    }

    private static bool IsTenantKeyType(Type type) => type == typeof(Guid) || type == typeof(Guid?);

    private static LambdaExpression BuildTenantFilter(Type clrType, FixedfyDbContext context)
    {
        var parameter = Expression.Parameter(clrType, "e");

        Expression organizationId = Expression.Property(parameter, OrganizationIdPropertyName);
        if (organizationId.Type == typeof(Guid))
        {
            // Comparación nullificada: con CurrentTenantId == null, `x = NULL` no iguala a ningún
            // valor ⇒ cero filas (documentado; jamás "todas").
            organizationId = Expression.Convert(organizationId, typeof(Guid?));
        }

        var contextRoot = Expression.Constant(context, context.GetType());
        var currentTenantId = Expression.Property(contextRoot, CurrentTenantIdProperty);

        return Expression.Lambda(Expression.Equal(organizationId, currentTenantId), parameter);
    }
}
