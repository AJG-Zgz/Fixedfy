using Fixedfy.Application.Notification.Ports;
using Fixedfy.Domain.Notification;
using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="Notification"/> (spec 009, tarea T2; implementa el
/// puerto exacto <see cref="INotificationRepository"/>). Comparte el <c>DbContext</c> scoped de
/// la petición como los demás repos: el staging (<see cref="AddAsync"/>) y el commit del caso de
/// uso (<c>IUnitOfWork.CommitAsync</c> que ya invocan los handlers de T1) participan de la MISMA
/// transacción (boundary transaccional del patrón 016; los handlers NO hacen save de repos).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15, spec US-4/US-5)</b>: cada lectura lleva el tenant Y el
/// destinatario como parámetros, con el filtro global de la convención como primera barrera
/// (enraizado en <c>FixedfyDbContext.CurrentTenantId</c>). Una notificación de otro tenant o de
/// otro usuario es indistinguible de una inexistente (null / 0 / no aparece) — sin oráculo
/// cross-tenant ni cross-user. NINGÚN método de lectura de feed usa <c>IgnoreQueryFilters</c>.
/// </para>
/// <para>
/// <b>Feed SOLO InApp (decisión T1 ratificada)</b>: <see cref="ListPagedAsync"/> y
/// <see cref="CountAsync"/> filtran SIEMPRE <c>Channel == InApp</c> — el canal in-app ES el
/// feed; las filas de email (Pending/Failed/Dead) viven fuera y las consume el job de entrega
/// vía <see cref="ListPendingEmailAsync"/> (delegada en <see cref="PendingEmailDeliveryQueue"/>,
/// la única lectura cross-tenant allowlistada H1).
/// </para>
/// <para>
/// <b>Paginación portable</b>: el ORDER BY de la página SQL usa <c>Id</c> (Guid —
/// <c>uniqueidentifier</c>/<c>uuid</c>), traducible por TODOS los motores (el ORDER BY sobre
/// <c>DateTimeOffset</c> NO es traducible por el proveedor SQLite, motor sandbox — precedente
/// documentado de <c>EfIncidentRepository.ListPagedAsync</c>). El ORDEN DE PRESENTACIÓN
/// (<c>OccurredAt</c> DESC + desempate por Id) lo aplica Application en memoria, como manda el
/// puerto: la clave SQL existe solo para dar estabilidad de pertenencia de página
/// (<c>Skip/Take</c> sin ORDER BY es indefinido).
/// </para>
/// </remarks>
public sealed class EfNotificationRepository(FixedfyDbContext dbContext) : INotificationRepository
{
    /// <summary>Pone en cola la creación (change tracker); el commit va por el UoW del handler.</summary>
    public Task AddAsync(Notification notification, CancellationToken cancellationToken = default)
        => dbContext.Notifications.AddAsync(notification, cancellationToken).AsTask();

    /// <summary>
    /// Lookup por id con la TRIPLE barrera del puerto (filtro global + tenant + destinatario):
    /// ajena/inexistente/otro-tenant devuelven <see langword="null"/> de forma uniforme.
    /// </summary>
    public Task<Notification?> GetAsync(
        NotificationId id,
        OrganizationId organizationId,
        Guid recipientUserId,
        CancellationToken cancellationToken = default)
        => dbContext.Notifications
            .FirstOrDefaultAsync(
                notification => notification.Id == id
                    && notification.OrganizationId == organizationId
                    && notification.RecipientUserId == UserId.From(recipientUserId),
                cancellationToken);

    /// <summary>Página del feed IN-APP del destinatario (US-4; ver remarks de la clase).</summary>
    public async Task<IReadOnlyList<Notification>> ListPagedAsync(
        OrganizationId organizationId,
        Guid recipientUserId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var recipient = UserId.From(recipientUserId);

        // El feed ES el canal in-app: las filas de email jamás entran (contrato del puerto).
        var query = dbContext.Notifications
            .Where(notification => notification.OrganizationId == organizationId
                && notification.RecipientUserId == recipient
                && notification.Channel == NotificationChannel.InApp);

        if (unreadOnly)
        {
            // Encadenado condicional (no OR parametrizado): SQL determinista por rama, dual-BD.
            query = query.Where(notification => notification.ReadAt == null);
        }

        return await query
            .OrderBy(notification => notification.Id) // estabilidad de Skip/Take (ver remarks)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Total del feed IN-APP con el MISMO filtro unread que la página (X-Total-Count, US-4).</summary>
    public Task<int> CountAsync(
        OrganizationId organizationId,
        Guid recipientUserId,
        bool unreadOnly,
        CancellationToken cancellationToken = default)
    {
        var recipient = UserId.From(recipientUserId);

        var query = dbContext.Notifications
            .Where(notification => notification.OrganizationId == organizationId
                && notification.RecipientUserId == recipient
                && notification.Channel == NotificationChannel.InApp);

        if (unreadOnly)
        {
            query = query.Where(notification => notification.ReadAt == null);
        }

        return query.CountAsync(cancellationToken);
    }

    /// <summary>
    /// Cola de entrega de EMAIL (US-3): delega en <see cref="PendingEmailDeliveryQueue"/>, la
    /// única lectura CROSS-TENANT del contexto Notification — ruta de plataforma allowlistada
    /// (H1) porque la consume el job del SISTEMA, actor técnico sin tenant de petición. El
    /// resultado es DETACHED (<c>AsNoTracking</c>): la mutación de la máquina de estados la hace
    /// el job cargando cada fila en un contexto con SU tenant resuelto (nunca este repositorio).
    /// </summary>
    public Task<IReadOnlyList<Notification>> ListPendingEmailAsync(
        int maxBatchSize,
        CancellationToken cancellationToken = default)
        => PendingEmailDeliveryQueue.ReadAsync(dbContext, maxBatchSize, cancellationToken);
}
