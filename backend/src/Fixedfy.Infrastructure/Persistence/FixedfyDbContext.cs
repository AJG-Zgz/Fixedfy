using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Contexto EF Core de Fixedfy. Agnóstico de motor: el proveedor se selecciona en composición
/// (<c>Database:Provider</c> → Postgres | SqlServer) y la convención de tenant se aplica en
/// <see cref="OnModelCreating"/> (tarea 3.4).
/// </summary>
/// <remarks>
/// <para>
/// Spec 001, decisión P1: SIN entidades, tablas ni migraciones de negocio en esta fase; las
/// <c>IEntityTypeConfiguration</c> legítimas llegarán con su spec. No es sellado a propósito para
/// que los tests de convención (tarea 3.3) registren entidades sintéticas antes de ejecutar esta
/// implementación; en producción se resuelve siempre como <see cref="FixedfyDbContext"/>.
/// </para>
/// <para>
/// El filtro de tenant se construye enraizado en <see cref="CurrentTenantId"/> —propiedad del
/// propio contexto— y no en el servicio <see cref="ITenantContext"/> capturado: EF cachea el modelo
/// por tipo de contexto, por lo que un filtro sobre el servicio congelaría el tenant de la primera
/// petición (fuga de aislamiento entre solicitudes). Con el valor actual, EF lo reevalúa por
/// instancia de contexto (patrón documentado en AGENTS.md §3/§15). El filtro global no es la única
/// defensa: sigue siendo obligación de handlers/repositorios (tarea 3.5+).
/// </para>
/// </remarks>
public class FixedfyDbContext(
    DbContextOptions<FixedfyDbContext> options,
    ITenantContext tenantContext) : DbContext(options)
{
    /// <summary>
    /// Tenant activo del contexto de ejecución, o <see langword="null"/> si no hay contexto
    /// resuelto. Nunca se alimenta de un valor enviado por el cliente: su origen es el puerto
    /// <see cref="ITenantContext"/> (derivado del JWT en la tarea 3.5).
    /// </summary>
    public Guid? CurrentTenantId => tenantContext.TenantId;

    /// <summary>Usuarios de autenticación (spec 002).</summary>
    public DbSet<User> Users => Set<User>();

    /// <summary>Refresh tokens rotativos: solo hashes SHA-256 (spec 002).</summary>
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>Auditoría de eventos de autenticación (spec 002).</summary>
    public DbSet<AuditLogRecord> AuditLogs => Set<AuditLogRecord>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configurations legítimas (por ejemplo, las sintéticas de los tests de convención) y,
        // en esta fase, ninguna de negocio (decisión P1). Se aplica por ensamblado propio; las
        // pruebas usan contextos derivados que registran sus entidades antes de llamar a base.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FixedfyDbContext).Assembly);

        // Convención multi-tenant: filtro global + índice para toda entidad con OrganizationId.
        // Se enraiza en `this` (la propiedad CurrentTenantId del contexto), no en el servicio
        // capturado: EF cachea el modelo por tipo y solo reevalúa por instancia los member
        // access enraizados en el contexto. Un filtro sobre ITenantContext congelaría en el
        // modelo cacheado el tenant de la primera petición (fuga de aislamiento).
        TenantModelConvention.Apply(modelBuilder, this);
    }
}
