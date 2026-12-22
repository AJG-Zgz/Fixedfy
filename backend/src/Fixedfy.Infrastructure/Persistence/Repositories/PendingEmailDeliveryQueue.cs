using Fixedfy.Application.Notification.Ports;
using Fixedfy.Domain.Notification;
using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Cola de lectura CROSS-TENANT de las notificaciones de email con ENTREGA PENDIENTE (spec 009,
/// US-3; consumida por <c>EmailNotificationDeliveryRunner</c> a través de
/// <c>INotificationRepository.ListPendingEmailAsync</c>). Son las filas
/// <c>Channel=Email</c> en <c>Pending</c> o <c>Failed</c> — el reintento de la máquina de
/// estados exige reprocesar las fallidas, y el agregado garantiza el techo de 3 fallos →
/// <c>Dead</c> (DLQ excluida del scan).
/// </summary>
/// <remarks>
/// <para>
/// <b>RUTA DE PLATAFORMA con IgnoreQueryFilters — EXENTA en la allowlist H1 (test guardián en
/// IgnoreQueryFiltersConventionTests)</b>. Justificación completa (AGENTS §15: el filtro global
/// no es la única defensa, y el escape queda acotado y documentado):
/// </para>
/// <list type="number">
/// <item>
/// <b>Quién</b>: el JOB de entrega de email del sistema (actor técnico, sin petición de usuario
/// ni tenant resuelto — mismo perfil que el job de retención de 004, exento por la misma razón).
/// </item>
/// <item>
/// <b>Por qué</b>: la cola es POR DISEÑO cross-tenant (el job procesa las filas de TODAS las
/// organizaciones); con el filtro global y contexto sin tenant la lectura pliega a cero filas
/// (WHERE FALSE) y el job sería incapaz de entregar nada.
/// </item>
/// <item>
/// <b>Qué</b>: SOLO lectura DETACHED (<c>AsNoTracking</c>) de filas <c>Channel=Email</c> en
/// <c>Pending</c>/<c>Failed</c> con payload sin PII (Guids + reference, spec §6). La consulta es
/// la ÚNICA instrucción con el escape en TODO el contexto Notification.
/// </item>
/// <item>
/// <b>Guard del job (la escritura JAMÁS usa este escape)</b>: cada fila se muta cargándola en un
/// contexto nuevo con el tenant RESUELTO DESDE LA PROPIA FILA
/// (<c>OrganizationId</c> leído de la BD, jamás del cliente) — el filtro global recarga la fila
/// solo si pertenece a ese tenant (segunda comprobación contra filas corruptas) y el
/// <c>TenantWriteInterceptor</c> (D4/016) rechaza el save si el contexto y la fila no coinciden.
/// </item>
/// <item>
/// <b>Exención por FQN</b>: el escáner H1 permite el uso POR TIPO COMPLETO — ningún otro tipo
/// (ni el resto de métodos de <c>EfNotificationRepository</c>) hereda la exención.
/// </item>
/// </list>
/// <para>
/// <b>Orden del lote</b>: <c>Id</c> (Guid — <c>uuid</c>/<c>uniqueidentifier</c>), traducible por
/// todos los motores (el ORDER BY sobre <c>DateTimeOffset</c> no es traducible por SQLite,
/// precedente de <c>EfIncidentRepository.ListPagedAsync</c>). Determinista POR MOTOR para el
/// <c>Take</c>; sin promesa FIFO de entrega (el orden del feed/entrega no es contrato de la
/// spec: la fila es independiente y los reintentos son por fila).
/// </para>
/// </remarks>
internal sealed class PendingEmailDeliveryQueue
{
    // Clase contenedora de miembros estáticos (NO static: el escáner de convención H1 resuelve el
    // tipo envolvente por declaración, y la exención por FQN exige que el tipo sea declarable).
    private PendingEmailDeliveryQueue()
    {
    }

    /// <summary>Lote DETACHED de notificaciones email pendientes (todas las organizaciones).</summary>
    public static async Task<IReadOnlyList<Notification>> ReadAsync(
        FixedfyDbContext dbContext,
        int maxBatchSize,
        CancellationToken cancellationToken = default)
    {
        // IgnoreQueryFilters EXENTO (H1): ruta de plataforma del job de entrega (ver remarks —
        // solo lectura detached de filas sin PII; la escritura va por contexto por-tenant).
        //
        // La cola incluye Pending Y Failed: el REINTENTO de la máquina de estados (US-3: 3 fallos
        // → Dead) exige reprocesar las filas con intento fallido — el agregado garantiza el
        // techo (MarkFailed lleva a Dead con el 3er fallo), de modo que "Pending | Failed" es
        // exactamente "email con reintentos pendientes" y la DLQ (Dead/Sent) queda excluida.
        var rows = await dbContext.Notifications
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(notification => notification.Channel == NotificationChannel.Email
                && (notification.Status == NotificationStatus.Pending
                    || notification.Status == NotificationStatus.Failed))
            .OrderBy(notification => notification.Id)
            .Take(maxBatchSize)
            .ToListAsync(cancellationToken);

        return rows;
    }
}
