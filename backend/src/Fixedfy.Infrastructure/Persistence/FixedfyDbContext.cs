using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Ticketing;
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
/// Spec 001, decisión P1: las entidades llegan con su spec. Desde spec 003 (T2/DB-01) existen las
/// <c>IEntityTypeConfiguration</c> de negocio (Organizations/Memberships junto a las de Identity
/// de 002), registradas por ensamblado; los tests de convención siguen pudiendo registrar
/// entidades sintéticas en contextos derivados; en producción se resuelve siempre como
/// <see cref="FixedfyDbContext"/>.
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

    /// <summary>
    /// Raíz del agregado de tenancy (spec 003). NO está sujeta al filtro global de tenant: es la
    /// entidad tenant (lookup por slug/id); el aislamiento vive en <see cref="Memberships"/>.
    /// </summary>
    public DbSet<Organization> Organizations => Set<Organization>();

    /// <summary>
    /// Membership del usuario en la organización (spec 003): el tenant activo y el rol. Sujeta al
    /// filtro global por <see cref="FixedfyDbContext.CurrentTenantId"/> vía la convención.
    /// </summary>
    public DbSet<Membership> Memberships => Set<Membership>();

    /// <summary>
    /// Categorías de la taxonomía (spec 005): configurables por tenant. Sujeta al filtro global
    /// por <see cref="FixedfyDbContext.CurrentTenantId"/> vía la convención (declara
    /// <c>OrganizationId</c> no nullable) y al índice único <c>(OrganizationId, NameKey)</c>.
    /// </summary>
    public DbSet<Category> Categories => Set<Category>();

    /// <summary>
    /// Prioridades de la taxonomía (spec 005): configurables por tenant. Sujeta al filtro global
    /// por <see cref="FixedfyDbContext.CurrentTenantId"/> vía la convención (declara
    /// <c>OrganizationId</c> no nullable) y al índice único <c>(OrganizationId, NameKey)</c>.
    /// </summary>
    public DbSet<Priority> Priorities => Set<Priority>();

    /// <summary>
    /// Incidencias del ticketing (spec 006): raíz del agregado creada por los members del
    /// tenant. Sujeta al filtro global por <see cref="FixedfyDbContext.CurrentTenantId"/> vía la
    /// convención (declara <c>OrganizationId</c> no nullable) y al índice único
    /// <c>(OrganizationId, Reference)</c> que arbitra la unicidad de la referencia humana (D1).
    /// Sin FKs: la validez de taxonomía/actor es lógica (validación en Application; joins de
    /// lectura en Infrastructure).
    /// </summary>
    public DbSet<Incident> Incidents => Set<Incident>();

    /// <summary>
    /// Contador de referencias por tenant (spec 006, D1): una fila por organización con el
    /// último número emitido; el incremento atómico vive en <c>EfReferenceCounter</c> (puerto
    /// <c>IReferenceCounter</c>). Registro de Infrastructure (patrón <c>AuditLogRecord</c>:
    /// Application solo ve el puerto). Sujeta al filtro global por
    /// <see cref="FixedfyDbContext.CurrentTenantId"/> vía la convención (declara
    /// <c>OrganizationId</c> no nullable, que además es su clave primaria).
    /// </summary>
    public DbSet<ReferenceCounterRecord> ReferenceCounters => Set<ReferenceCounterRecord>();

    /// <summary>
    /// Comentarios de la conversación de una incidencia (spec 007 §3): entidad HIJA de la raíz
    /// <see cref="Incident"/> que se persiste y se lee SIEMPRE a través de ella (el repositorio
    /// hidrata la colección privada <c>_comments</c> y da de alta las nuevas vía raíz). Registro
    /// de Infrastructure (patrón <c>AuditLogRecord</c>: Application solo ve la colección del
    /// agregado). Sujeta al filtro global por <see cref="FixedfyDbContext.CurrentTenantId"/>
    /// mediante el filtro explícito de <see cref="OnModelCreating"/>: la entidad NO declara la
    /// propiedad <c>OrganizationId</c> (el Domain de 007 la lleva como propiedad SHADOW de
    /// Infrastructure, ver <c>IncidentCommentConfiguration</c), de modo que la convención no
    /// puede construir su filtro por reflexión de propiedad CLR y el filtro se declara AQUÍ con
    /// <c>EF.Property</c>, replicando EXACTAMENTE el contrato de la convención para columnas no
    /// nullable (ver <see cref="TenantModelConvention.BuildTenantFilter"/>: comparación
    /// nullificada ⇒ con contexto sin tenant, cero filas — jamás «todas»).
    /// </summary>
    public DbSet<IncidentComment> IncidentComments => Set<IncidentComment>();

    /// <summary>
    /// Adjuntos de una incidencia (spec 008 §3): entidad HIJA de la raíz <see cref="Incident"/>
    /// que se persiste y se lee SIEMPRE a través de ella (el repositorio hidrata la colección
    /// privada <c>_attachments</c> y da de alta las nuevas vía raíz). Registro de Infrastructure
    /// (patrón <c>IncidentComment</c>: Application solo ve la colección del agregado). Sujeta al
    /// filtro global por <see cref="FixedfyDbContext.CurrentTenantId"/> mediante el filtro
    /// explícito de <see cref="OnModelCreating"/>: la entidad NO declara la propiedad
    /// <c>OrganizationId</c> (el Domain de 008 la lleva como propiedad SHADOW de Infrastructure,
    /// ver <c>AttachmentConfiguration</c>), de modo que la convención no puede construir su
    /// filtro por reflexión de propiedad CLR y el filtro se declara AQUÍ con <c>EF.Property</c>,
    /// replicando EXACTAMENTE el contrato de la convención para columnas no nullable (ver
    /// <see cref="TenantModelConvention.BuildTenantFilter"/>: comparación nullificada ⇒ con
    /// contexto sin tenant, cero filas — jamás «todas»).
    /// </summary>
    public DbSet<Fixedfy.Domain.Ticketing.Attachment> Attachments => Set<Fixedfy.Domain.Ticketing.Attachment>();

    /// <summary>
    /// Contador del round-robin de asignación por <c>(OrganizationId, CategoryId)</c> (spec 007,
    /// D3): una fila por pareja; el incremento atómico vive en <c>EfAssignmentCounter</c> (puerto
    /// <c>IAssignmentCounter</c>). Registro de Infrastructure (patrón
    /// <c>ReferenceCounterRecord</c>). Sujeta al filtro global por
    /// <see cref="FixedfyDbContext.CurrentTenantId"/> vía la convención (declara la propiedad
    /// <c>OrganizationId</c> no nullable, parte de su clave primaria compuesta).
    /// </summary>
    public DbSet<AssignmentCounterRecord> AssignmentCounters => Set<AssignmentCounterRecord>();

    /// <summary>
    /// Notificaciones in-app y de email (spec 009): CONSUMIDOR terminal de los eventos de
    /// Ticketing. Raíz del contexto Notification mapeada standalone SIN FKs (patrón 006/008;
    /// <c>IncidentId</c> y <c>RecipientUserId</c> son Guids opacos). Sujeta al filtro global por
    /// <see cref="FixedfyDbContext.CurrentTenantId"/> vía la convención (declara la propiedad
    /// <c>OrganizationId</c> no nullable como VO con conversión a Guid, mismo patrón que
    /// <c>Incidents</c>) y a la escritura por el <see cref="TenantWriteInterceptor"/> (D4 de 016,
    /// spec 009 §6). <b>Excepción documentada de lectura</b>: la cola de entrega de email
    /// (<c>ListPendingEmailAsync</c> → <c>PendingEmailDeliveryQueue</c>) lee cross-tenant con
    /// <c>IgnoreQueryFilters</c> como RUTA DE PLATAFORMA allowlistada en H1 (actor técnico del
    /// job, filas sin PII); TODA ESCRITURA del job va por un contexto con el tenant RESUELTO POR
    /// FILA, donde el interceptor fail-closed vuelve a validar la correspondencia.
    /// </summary>
    public DbSet<Fixedfy.Domain.Notification.Notification> Notifications => Set<Fixedfy.Domain.Notification.Notification>();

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
        // capturado: EF cachea el modelo por tipo y solo reevalúa por INSTANCIA los member
        // access enraizados en el contexto. Un filtro sobre ITenantContext congelaría en el
        // modelo cacheado el tenant de la primera petición (fuga de aislamiento).
        //
        // IncidentComment (spec 007) y Attachment (spec 008) declaran SU filtro ANTES de la
        // convención: su columna de tenant es una propiedad SHADOW de Infrastructure (la entidad
        // de Domain no la lleva), y la convención construye su filtro por reflexión de propiedad
        // CLR — imposible sobre shadow. El filtro de abajo replica el contrato EXACTO de la
        // convención para columnas no nullable (BuildTenantFilter: comparación nullificada con
        // CurrentTenantId ⇒ con contexto sin tenant resuelto el SQL pliega a WHERE FALSE / 0 = 1
        // / WHERE 0 — cero filas, jamás «todas»; mismo patrón verificado empíricamente en EF 8).
        // La convención (que no pisa filtros existentes) sigue aportando el índice mono-columna
        // de aislamiento con get-or-create.
        modelBuilder
            .Entity<Fixedfy.Domain.Ticketing.IncidentComment>()
            .HasQueryFilter(comment =>
                EF.Property<Guid>(comment, TenantModelConvention.OrganizationIdPropertyName)
                == CurrentTenantId);

        modelBuilder
            .Entity<Fixedfy.Domain.Ticketing.Attachment>()
            .HasQueryFilter(attachment =>
                EF.Property<Guid>(attachment, TenantModelConvention.OrganizationIdPropertyName)
                == CurrentTenantId);

        TenantModelConvention.Apply(modelBuilder, this);

        // AUD-05/DB-02 (spec 003, triage AUD-01): AuditLogs entra en el contrato de aislamiento
        // por tenant. La entidad usa `TenantId` (nullable: hay eventos de auditoría sin
        // organización resuelta, p. ej. intentos de login previos a derivar el tenant) y por
        // tanto NO activa la convención (que se dispara por la propiedad `OrganizationId`):
        // sin este filtro explícito, cualquier lector futuro (Reporting, endpoints admin)
        // leería cross-tenant sin protección de modelo. La escritura actual (EfAuditLogger,
        // spec 002) no cambia: los registros siguen llevando el tenant correcto.
        //
        // El filtro replica EXACTAMENTE el contrato de la convención para columnas nullable
        // (CR-P1, ver TenantModelConvention.BuildTenantFilter): guarda `IS NOT NULL` + igualdad
        // con el tenant activo. La guarda NO es opcional: sin ella, con contexto sin tenant
        // resuelto, EF expande la igualdad nullificada a `(col = @p) OR (col IS NULL AND @p IS
        // NULL)` y el SQL resultante sería `WHERE TenantId IS NULL` — el camino sin tenant
        // devolvería TODAS las filas huérfanas. Con la guarda, una fila `TenantId IS NULL` no
        // pertenece a ninguna organización y jamás es visible (mismo contrato de huérfanos).
        //
        // El filtro está enraizado en `this` (CurrentTenantId), NO en el servicio ITenantContext
        // capturado: EF cachea el modelo por tipo de contexto y solo reevalúa por INSTANCIA los
        // member access enraizados en el contexto; un filtro sobre el servicio congelaría en el
        // modelo cacheado el tenant de la primera petición (fuga de aislamiento entre
        // solicitudes). Es el mismo patrón probado de TenantModelConvention (AGENTS.md §3/§15).
        modelBuilder.Entity<AuditLogRecord>()
            .HasQueryFilter(log => log.TenantId != null && log.TenantId == CurrentTenantId);
    }
}
