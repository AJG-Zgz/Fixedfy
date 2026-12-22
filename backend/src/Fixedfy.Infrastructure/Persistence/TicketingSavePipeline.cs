using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Persistence.Configurations;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// PIPELINE INTERNO COMPARTIDO de guardado del Ticketing (spec 016, D3): el estampado de hijas
/// de la raíz <c>Incident</c> (sombras <c>IncidentId</c>/<c>OrganizationId</c>), el alta de
/// hijas nuevas, el <c>SaveChanges</c> del contexto scoped compartido, la traducción de
/// violaciones de unicidad a las excepciones de dominio (<c>ReferenceConflictException</c> de
/// 006 y las tipadas de taxonomía de 005) y la confirmación de la transacción ambiente. Es una
/// pieza de PLATAFORMA de Infrastructure que invoca <see cref="EfUnitOfWork.CommitAsync"/> (el
/// commit del caso de uso, T2) — <see cref="Repositories.EfIncidentRepository.SaveChangesAsync"/>
/// conserva la firma del puerto de T1 pero DELEGA aquí, de modo que la semántica de guardado
/// tiene UNA única implementación (sin duplicados) y el repositorio queda solo con carga/consulta.
/// </summary>
/// <remarks>
/// <para>
/// <b>Orden del pipeline</b>: (1) estampado de hijas nuevas (con el detector de cambios
/// apagado — ver <see cref="StageNewChildren"/>); (2) <c>SaveChangesAsync</c> del contexto
/// compartido, donde el <see cref="TenantWriteInterceptor"/> valida la escritura por tenant
/// (D4, fail-closed); (3) ante CUALQUIER fallo, rollback de la transacción ambiente + higiene de
/// higiene (desacople de altas pendientes dentro de los traductores) y re-lanzamiento traducido
/// o intacto; (4) en éxito, commit de la transacción ambiente abierta por los contadores de
/// 006/007 (idempotente: sin transacción, el save es el implícito de EF).
/// </para>
/// <para>
/// <b>Traducción de unicidad</b>: <see cref="Repositories.IncidentUniqueViolationTranslator"/>
/// primero (índice <c>(OrganizationId, Reference)</c> → <see cref="ReferenceConflictException"/>,
/// que el handler de creación captura para reintentar con un NUEVO número del contador) y
/// <see cref="Repositories.TaxonomyUniqueViolationTranslator"/> después (índices
/// <c>(OrganizationId, NameKey)</c> → excepciones tipadas del puerto de 005, que lanzan dentro).
/// El UoW es el punto de commit común de Ticketing desde T1 (los handlers de taxonomía ya no
/// pasan por <c>EfCategoryRepository.SaveChangesAsync</c>/<c>EfPriorityRepository.SaveChangesAsync</c>),
/// de modo que ambos traductores viven aquí; la discriminación es por índice/entidad y las
/// señales ambiguas/mixtas NO se traducen (la excepción original sube — jamás se reclasifica un
/// 500).
/// </para>
/// <para>
/// <b>Aislamiento (AGENTS §15)</b>: el rollback ante fallo deshace la transacción COMPLETA —
/// incluido el incremento del contador de referencias que la misma transacción abrió — de modo
/// que jamás queda un número consumido sin incidente ni un contador desincronizado.
/// </para>
/// </remarks>
internal static class TicketingSavePipeline
{
    /// <summary>
    /// Guardado + commit del caso de uso (misma semántica que el antiguo
    /// <c>EfIncidentRepository.SaveChangesAsync</c>, extraída aquí para el UoW).
    /// </summary>
    public static async Task SaveChangesAsync(FixedfyDbContext dbContext, CancellationToken cancellationToken)
    {
        StageNewChildren(dbContext);

        try
        {
            // El TenantWriteInterceptor (D4) valida aquí toda escritura Added/Modified antes de
            // emitir SQL; su rechazo (TenantWriteViolationException) sube sin persistir nada y
            // el rollback de abajo deshace la transacción ambiente (higiene).
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // La transacción ambiente se deshace SIEMPRE ante un save fallido (higiene: el
            // contexto scoped no queda con una transacción a medio abrir) — patrón del antiguo
            // SaveChangesAsync del repositorio de incidentes.
            await RollbackAmbientTransactionAsync(dbContext, cancellationToken);

            if (exception is DbUpdateException uniqueCandidate)
            {
                if (IncidentUniqueViolationTranslator.TryTranslate(dbContext, uniqueCandidate))
                {
                    throw new ReferenceConflictException(uniqueCandidate);
                }

                // Lanza la excepción tipada del puerto de 005 si la violación es de la
                // taxonomía; si no lo es, propaga la original intacta.
                TaxonomyUniqueViolationTranslator.TryTranslate(dbContext, uniqueCandidate);
            }

            throw;
        }

        // Commit de la transacción ambiente abierta por los contadores (idempotente). El
        // dispose del IDbContextTransaction tras el commit es parte del patrón probado de 006.
        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// Deshace y libera la transacción ambiente del contexto, si la hay (higiene ante fallo del
    /// caso de uso; no-op sin transacción).
    /// </summary>
    public static async Task RollbackAmbientTransactionAsync(FixedfyDbContext dbContext, CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// Alta de las hijas nuevas de la raíz (007 US-3 conversación; 008 US-1 adjuntos —
    /// integridad lógica sin FK, plan §4): las hijas añadidas vía <c>Incident.AddComment</c>/
    /// <c>Incident.AddAttachment</c> llegan SIN relación EF (la navegación está excluida del
    /// modelo) y SIN propiedades de enlace (shadow). Se recorren las raíces tracked del
    /// contexto y toda hija DETACHED se estampa con <c>IncidentId</c>/<c>OrganizationId</c>
    /// tomados SIEMPRE de la raíz propietaria del tenant (jamás de un valor externo — AGENTS
    /// §15) y se marca Added. Las hijas cargadas por <c>GetAsync</c> están tracked (Unchanged)
    /// y no se re-alta; los comentarios y adjuntos no mutan ni se borran (sin edición/borrado —
    /// fuera de alcance).
    /// </summary>
    /// <remarks>
    /// El barrido del tracker corre con el DETECTOR DE CAMBIOS DESACTIVADO y restaurado SIEMPRE
    /// (higiene del contexto scoped): sin este apagado, <c>Entries&lt;Incident&gt;()</c> fuerza
    /// un DetectChanges que, ante una raíz Added con hijas detached en su colección (la
    /// conversación/adjuntos NO son navegaciones mapeadas), re-entra en el EntityReferenceMap
    /// del change tracker y revienta con «Collection was modified» (evidenciado en la batería
    /// offline de 007). Con el detector desactivado la lectura del tracker y las altas no
    /// compiten por el mapa de referencias; el estado del resto del agregado (la raíz
    /// Modified/Added) ya está descubierto por las operaciones previas del contexto.
    /// </remarks>
    public static void StageNewChildren(FixedfyDbContext dbContext)
    {
        var autoDetectChanges = dbContext.ChangeTracker.AutoDetectChangesEnabled;
        dbContext.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            foreach (var incidentEntry in dbContext.ChangeTracker.Entries<Fixedfy.Domain.Ticketing.Incident>().ToList())
            {
                var incident = incidentEntry.Entity;

                foreach (var comment in incident.Comments.ToList())
                {
                    var commentEntry = dbContext.Entry(comment);
                    if (commentEntry.State != EntityState.Detached)
                    {
                        continue; // ya tracked (Unchanged cargado o Added estampado antes)
                    }

                    var added = dbContext.IncidentComments.Add(comment);
                    added.Property(IncidentCommentConfiguration.IncidentIdShadowName).CurrentValue =
                        incident.Id.Value;
                    added.Property(IncidentCommentConfiguration.OrganizationIdShadowName).CurrentValue =
                        incident.OrganizationId.Value;
                }

                foreach (var attachment in incident.Attachments.ToList())
                {
                    var attachmentEntry = dbContext.Entry(attachment);
                    if (attachmentEntry.State != EntityState.Detached)
                    {
                        continue; // ya tracked (Unchanged cargado o Added estampado antes)
                    }

                    var added = dbContext.Attachments.Add(attachment);
                    added.Property(AttachmentConfiguration.IncidentIdShadowName).CurrentValue =
                        incident.Id.Value;
                    added.Property(AttachmentConfiguration.OrganizationIdShadowName).CurrentValue =
                        incident.OrganizationId.Value;
                }
            }
        }
        finally
        {
            dbContext.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }
    }
}
