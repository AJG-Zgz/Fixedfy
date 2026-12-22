using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// <b>Criterio estrella D4</b> (spec 016; hallazgo DB-002/BE-201 del acta OWASP Fase 2):
/// <c>SaveChangesInterceptor</b> fail-closed que gobierna la ESCRITURA por tenant. Los filtros
/// globales de la convención (<see cref="TenantModelConvention"/>) solo gobiernan consultas —
/// ningún <c>INSERT</c>/<c>UPDATE</c> del change tracker pasa por ellos. Este interceptor cierra
/// esa brecha: antes de que <c>SaveChanges</c> emita una sola sentencia, valida TODA entidad
/// <c>Added</c>/<c>Modified</c> con propiedad de tenant contra el tenant del contexto; ante
/// divergencia rechaza el <c>SaveChanges</c> COMPLETO (nada se persiste — jamás un rechazo
/// parcial o silencioso).
/// </summary>
/// <remarks>
/// <para>
/// <b>Resolución del tenant (misma fuente que los filtros de lectura)</b>: el valor se lee de
/// <see cref="FixedfyDbContext.CurrentTenantId"/> del PROPIO contexto que ejecuta el save (el
/// interceptor recibe el contexto en <see cref="DbContextEventData.Context"/>), que es la
/// propiedad enraizada por la convención en los filtros globales y a su vez proviene del
/// <see cref="ITenantContext"/> scoped (derivado del JWT en Api — jamás de un valor del cliente,
/// AGENTS §15). El <see cref="ITenantContext"/> inyectado en el constructor es solo el fallback
/// para contextos que no sean <see cref="FixedfyDbContext"/>.
/// </para>
/// <para>
/// <b>Contrato de validación por tipo de propiedad</b>:
/// </para>
/// <list type="number">
/// <item>
/// Entidades con propiedad <c>OrganizationId</c> REAL o SHADOW (Incidents, Memberships,
/// Categories, Priorities, ReferenceCounters, AssignmentCounters y las hijas shadow
/// <c>IncidentComment</c>/<c>Attachment</c> — el <see cref="EntityEntry.Property(string)"/>
/// alcanza ambas): el valor debe ser NO nulo e IGUAL al tenant del contexto. Contexto SIN
/// tenant ⇒ rechazar SIEMPRE (equivalente en escritura al <c>WHERE FALSE</c> de lectura),
/// SALVO la allowlist de bootstrap (siguiente punto).
/// </item>
/// <item>
/// <b>Allowlist explícita de bootstrap (patrón H1)</b>: una entidad <c>Added</c> cuyo
/// <c>OrganizationId</c> coincide con el Id de una <see cref="Organization"/> TAMBIÉN
/// <c>Added</c> en el MISMO lote se admite aunque el contexto no tenga tenant. Es la única ruta
/// legítima de creación de un tenant desde fuera de cualquier tenant (provisioning anónimo de
/// 003 — <c>ProvisionOrganizationCommand</c> es <c>.AllowAnonymous()</c>— y su variante de seed,
/// <see cref="DevSeedRunner"/>): la membership del fundador pertenece a la organización NUEVA
/// que se está creando en el mismo commit. Nunca es un bypass silencioso: (a) exige un
/// <c>INSERT</c> de la organización en el mismo lote; si su PK ya existe el save COMPLETO
/// revienta por el índice de la clave, sin escribir nada; (b) la nueva organización solo es
/// visible para su propio tenant; (c) no ampara modificaciones (<c>Modified</c>) ni filas de
/// organizaciones preexistentes.
/// </item>
/// <item>
/// <c>AuditLogRecord</c> (contrato ACTUAL de 002/004: <c>TenantId</c> nullable): si la entrada
/// NO reclama tenant (<c>TenantId == null</c>) se admite (eventos previos a derivar el tenant —
/// intentos de login anónimos, tick de retención; el filtro de lectura los excluye para todos
/// los tenants). Si reclama tenant Y el contexto también lo tiene resuelto, deben COINCIDIR
/// (p. ej. el pipeline de auditoría autenticado). Si reclama tenant y el contexto NO lo tiene
/// (login, refresh, lockout — el actor se resuelve DESPUÉS del request anónimo), se admite con
/// su contrato actual: la fila queda atribuida al tenant reclamado y visible solo para él —
/// el comportamiento EXACTO previo a esta spec (D5: invariantes intactas).
/// </item>
/// <item>
/// Entidades sin propiedad de tenant (Users, RefreshTokens, Organizations, hijos de 2FA):
/// fuera del criterio (su aislamiento vive en otros controles; <c>RefreshToken.TenantId</c> es
/// dato del token, no frontera de escritura — D4 delimita el alcance a <c>OrganizationId</c> +
/// <c>AuditLogRecord</c>).
/// </item>
/// </list>
/// <para>
/// <b>Alcance honesto (registro)</b>: el interceptor se registra junto a las opciones del
/// <see cref="FixedfyDbContext"/> en la composición DI (<c>AddFixedfyDatabase</c>), de modo que
/// protege TODO contexto resuelto por DI (Api y jobs — la realidad de producción). Contextos
/// construidos A MANO (runner de seed en Development/Test y contextos de prueba) se montan con
/// sus propias opciones: el seed resuelve su tenant propio (<c>DevSeedTenantContext</c>) y sus
/// escrituras de membership coinciden con él; los contextos de prueba que ejerciten el
/// criterio registran el interceptor explícitamente en sus opciones (los tests nuevos lo
/// hacen).
/// </para>
/// </remarks>
public sealed class TenantWriteInterceptor : SaveChangesInterceptor
{
    /// <summary>Nombre de la propiedad de tenant de las entidades por organización (real o shadow).</summary>
    public const string OrganizationIdPropertyName = TenantModelConvention.OrganizationIdPropertyName;

    /// <summary>Nombre de la propiedad de tenant del registro de auditoría (contrato 002).</summary>
    public const string AuditTenantPropertyName = nameof(AuditLogRecord.TenantId);

    private const string OrganizationIdPropertyNameIdentity = nameof(Organization.Id);

    private readonly ITenantContext _fallbackTenantContext;

    public TenantWriteInterceptor(ITenantContext fallbackTenantContext)
    {
        _fallbackTenantContext = fallbackTenantContext;
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Validate(eventData);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Validate(eventData);
        return ValueTask.FromResult(result);
    }

    private void Validate(DbContextEventData eventData)
    {
        var context = eventData.Context;
        if (context is null)
        {
            return; // sin contexto no hay change tracker que validar
        }

        // MISMA resolución que los filtros globales de lectura: el tenant es una propiedad del
        // contexto que ejecuta el save (enraizada en el ITenantContext scoped de la petición).
        var currentTenantId = context is FixedfyDbContext fixedfyContext
            ? fixedfyContext.CurrentTenantId
            : _fallbackTenantContext.TenantId;

        var entries = context.ChangeTracker.Entries().ToList();
        if (entries.Count == 0)
        {
            return;
        }

        HashSet<Guid>? bootstrapOrganizationIds = null;

        foreach (var entry in entries)
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            // Contrato 002: auditoría con su propiedad nullable propia (ver remarks, punto 3).
            if (entry.Metadata.ClrType == typeof(AuditLogRecord))
            {
                ValidateAuditLogEntry(entry, currentTenantId);
                continue;
            }

            // Entidades por organización (propiedad real o shadow). Sin la propiedad → fuera del criterio.
            var tenantProperty = entry.Metadata.FindProperty(OrganizationIdPropertyName);
            if (tenantProperty is null)
            {
                continue;
            }

            var claimedTenant = ReadTenantGuid(tenantProperty, entry.Property(OrganizationIdPropertyName).CurrentValue);

            // Contexto SIN tenant: rechazar toda escritura, salvo la allowlist de bootstrap.
            if (currentTenantId is null)
            {
                bootstrapOrganizationIds ??= CollectBootstrapOrganizationIds(entries);

                var bootstrapAllowed = entry.State == EntityState.Added
                    && claimedTenant.HasValue
                    && bootstrapOrganizationIds.Contains(claimedTenant.Value);

                if (!bootstrapAllowed)
                {
                    throw new TenantWriteViolationException(
                        $"Escritura rechazada (fail-closed): el contexto no tiene tenant resuelto y la entidad " +
                        $"'{entry.Metadata.ClrType.Name}' en estado {entry.State} no es un bootstrap de tenant " +
                        $"(allowlist H1: organización Added en el mismo lote con Id == OrganizationId de la fila). " +
                        $"OrganizationId reclamado: {claimedTenant?.ToString() ?? "null"}.");
                }

                continue;
            }

            // Contexto CON tenant: la fila debe reclamar ESE tenant (huérfanos y cruzados fuera).
            if (claimedTenant is null)
            {
                throw new TenantWriteViolationException(
                    $"Escritura rechazada (fail-closed): la entidad '{entry.Metadata.ClrType.Name}' en estado " +
                    $"{entry.State} no reclama organización (OrganizationId null) y el contexto tiene el tenant " +
                    $"{currentTenantId.Value}.");
            }

            if (claimedTenant.Value != currentTenantId.Value)
            {
                throw new TenantWriteViolationException(
                    $"Escritura rechazada (fail-closed): la entidad '{entry.Metadata.ClrType.Name}' en estado " +
                    $"{entry.State} reclama la organización {claimedTenant.Value} y el contexto tiene el tenant " +
                    $"{currentTenantId.Value} — nada se persiste.");
            }
        }
    }

    private static void ValidateAuditLogEntry(EntityEntry entry, Guid? currentTenantId)
    {
        var claimedTenant = ReadTenantGuid(
            entry.Metadata.FindProperty(AuditTenantPropertyName),
            entry.Property(AuditTenantPropertyName).CurrentValue);

        if (claimedTenant is null)
        {
            return; // contrato 002: entradas sin tenant (anónimas / job de plataforma)
        }

        if (currentTenantId is null)
        {
            return; // contrato 002: eventos de rutas anónimas que resuelven el actor a posteriori (login/refresh)
        }

        if (claimedTenant.Value != currentTenantId.Value)
        {
            throw new TenantWriteViolationException(
                $"Escritura de auditoría rechazada (fail-closed): la entrada reclama el tenant " +
                $"{claimedTenant.Value} y el contexto tiene el tenant {currentTenantId.Value} — nada se persiste.");
        }
    }

    /// <summary>
    /// Ids de las organizaciones <c>Added</c> del lote (allowlist de bootstrap): el value object
    /// <see cref="OrganizationId"/> se lleva a su valor de proveedor <see cref="Guid"/> con el
    /// mismo convertidor declarado en la configuración.
    /// </summary>
    private static HashSet<Guid> CollectBootstrapOrganizationIds(List<EntityEntry> entries)
    {
        return entries
            .Where(entry => entry.State == EntityState.Added && entry.Metadata.ClrType == typeof(Organization))
            .Select(entry => ReadTenantGuid(
                    entry.Metadata.FindProperty(OrganizationIdPropertyNameIdentity),
                    entry.Property(OrganizationIdPropertyNameIdentity).CurrentValue) ?? Guid.Empty)
            .ToHashSet();
    }

    /// <summary>
    /// Valor de la propiedad de tenant en espacio de proveedor (<see cref="Guid"/>): las
    /// propiedades shadow y los registros de Infrastructure ya son <see cref="Guid"/>; los value
    /// objects (Membership/Incident/Category/Priority/Organization) llegan a través del
    /// convertidor declarado en su configuración (misma vía que emite el filtro global).
    /// </summary>
    private static Guid? ReadTenantGuid(IReadOnlyProperty? property, object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is Guid guid)
        {
            return guid;
        }

        var converter = property?.GetValueConverter();
        return converter is null
            ? null
            : converter.ConvertToProvider(value) as Guid?;
    }
}
