using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Notification;
using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Notifications;

/// <summary>
/// Resultado de UN tick del job de entrega de email (spec 009, US-3; observable para tests y
/// logs del host sin PII: solo conteos e ids técnicos).
/// </summary>
/// <param name="Skipped">Tick NoOp: canal SMTP sin configurar (la cola NO se consume).</param>
/// <param name="Examined">Filas Pending extraídas del lote (0 en skip).</param>
/// <param name="Sent">Filas entregadas (<see cref="NotificationStatus.Sent"/>) en este tick.</param>
/// <param name="Failed">Filas con un intento fallido registrado este tick
/// (<see cref="NotificationStatus.Failed"/> o <see cref="NotificationStatus.Dead"/> al agotar
/// los 3 reintentos).</param>
public sealed record EmailDeliveryTickOutcome(bool Skipped, int Examined, int Sent, int Failed)
{
    /// <summary>Tick omitido observable (SMTP sin configurar: fail-closed, no quema reintentos).</summary>
    public static readonly EmailDeliveryTickOutcome SkippedOutcome = new(true, 0, 0, 0);
}

/// <summary>
/// Runner del job de entrega de notificaciones por EMAIL (spec 009, US-3/plan §8): procesa la
/// cola cross-tenant (<c>INotificationRepository.ListPendingEmailAsync</c>) en LOTES, resuelve la
/// dirección del destinatario por JOIN (Membership × Users — JAMÁS persistida, sin PII), renderiza
/// la plantilla i18n y transita la máquina de estados (<c>MarkSent</c>/<c>MarkFailed</c>, 3er
/// fallo → <see cref="NotificationStatus.Dead"/>, DLQ). In-fraestructura SIN referencia a
/// Hosting.Abstractions (patrón <c>DevSeedRunner</c>/<c>RetentionAnonymizationJobRunner</c>): el
/// adaptador <c>IHostedService</c> con el bucle <c>PeriodicTimer</c> (~30 s) lo monta Api (T3)
/// resolviendo este singleton.
/// </summary>
/// <remarks>
/// <para>
/// <b>Contexto del job y aislamiento (decisión documentada de T2, la MÁS segura de las dos
/// opciones de T1)</b>: la lectura del lote es la única ruta cross-tenant allowlistada (H1,
/// <c>PendingEmailDeliveryQueue</c>); la ESCRITURA de cada fila va por un contexto NUEVO con el
/// tenant RESUELTO DESDE LA PROPIA FILA (<c>OrganizationId</c> leído de la BD, jamás del cliente).
/// Así (a) el filtro global re-lee la fila solo si pertenece a ese tenant (rechazo de filas
/// corruptas), y (b) el <c>TenantWriteInterceptor</c> (D4/016) valida cada save — no hace falta
/// meter el job en ninguna allowlist de escritura del interceptor.
/// </para>
/// <para>
/// <b>Reintentos</b>: los intentos del lote son SECUENCIALES (un tick, una pasada; el backoff
/// temporal lo da el período del bucle del host). Un fallo SMTP incrementa
/// <see cref="Notification.Attempts"/> con un código técnico sin PII; el tercer fallo agota la
/// cola → Dead (US-3). Las filas ya entregadas/muertas se excluyen por su estado al recargar.
/// </para>
/// <para>
/// <b>SMTP sin configurar</b> (fail-closed): el tick NO consume la cola — una configuración
/// incompleta no es un fallo de entrega y no debe quemar los reintentos de las filas (se
/// registra una vez por tick a nivel Debug/Warning).
/// </para>
/// <para>
/// <b>At-least-once</b>: el envío precede a la persistencia del resultado; si el proceso muere
/// entre ambos, la fila sigue Pending y se reenvía (email duplicado posible, jamás pérdida).
/// Aceptado en v1 (documentado en la spec §6: la respuesta HTTP original nunca depende del email).
/// </para>
/// <para>
/// <b>Errores no rompen el tick</b>: el fallo de UNA fila no aborta el lote; los fallos de BD
/// (resolución de datos/save) se registran y dejan la fila Pending para el próximo tick.
/// </para>
/// </remarks>
public sealed class EmailNotificationDeliveryRunner(
    IServiceScopeFactory scopeFactory,
    IEmailSender emailSender,
    EmailNotificationTemplateRenderer templates,
    IOptions<SmtpOptions> smtpOptions,
    IOptions<EmailDeliveryOptions> deliveryOptions,
    IDateTimeProvider clock,
    ILogger<EmailNotificationDeliveryRunner> logger)
{
    /// <summary>Códigos técnicos de fallo (sin PII; columna <c>LastErrorCode</c> ≤64).</summary>
    public const string UnresolvedRecipientCode = "EmailDelivery.UnresolvedRecipient";
    public const string IncidentMissingCode = "EmailDelivery.IncidentMissing";
    public const string SmtpFailureCode = "EmailDelivery.SmtpFailure";
    public const string TemplateMissingCode = "EmailDelivery.TemplateMissing";

    /// <summary>Ejecuta UN tick ahora (lo usa el bucle del host y los tests).</summary>
    public async Task<EmailDeliveryTickOutcome> ExecuteOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!smtpOptions.Value.IsConfigured)
        {
            logger.LogWarning(
                "Job de entrega de email omitido: el canal SMTP no está configurado " +
                "(Smtp:Host/Smtp:FromAddress ausentes). La cola de email PENDIENTE NO se consume.");
            return EmailDeliveryTickOutcome.SkippedOutcome;
        }

        try
        {
            // El SCOPE DEL TICK permanece abierto durante TODA la pasada: las opciones del
            // contexto (y los servicios internos de EF atados al proveedor de la app) viven
            // mientras los contextos POR FILA se construyen y ejecutan — cerrar el scope antes
            // de la pasada provoca ObjectDisposedException en el primer contexto por fila
            // (causa raiz diagnosticada en los tests offline de T2).
            using var scope = scopeFactory.CreateScope();
            var contextOptions = scope.ServiceProvider
                .GetRequiredService<DbContextOptions<FixedfyDbContext>>();
            var repository = scope.ServiceProvider.GetRequiredService<INotificationRepository>();

            var batch = await repository.ListPendingEmailAsync(
                Math.Max(1, deliveryOptions.Value.BatchSize), cancellationToken);

            var sent = 0;
            var failed = 0;

            foreach (var queued in batch)
            {
                var outcome = await DeliverAsync(contextOptions, queued, cancellationToken);
                if (outcome)
                {
                    sent++;
                }
                else
                {
                    failed++;
                }
            }

            return new EmailDeliveryTickOutcome(false, batch.Count, sent, failed);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "El tick de entrega no pudo leer la cola de email pendiente ({ExceptionType}); se reintentará en el próximo ciclo.",
                exception.GetType().Name);
            return new EmailDeliveryTickOutcome(false, 0, 0, 0);
        }
    }

    /// <summary>
    /// Entrega UNA fila en un contexto con SU tenant resuelto. <see langword="true"/> = sent;
    /// <see langword="false"/> = fila omitida o fallo registrado (reintento/DLQ); excepción =
    /// fallo de BD que deja la fila Pending (el próximo tick reintenta).
    /// </summary>
    private async Task<bool> DeliverAsync(
        DbContextOptions<FixedfyDbContext> contextOptions,
        Notification queued,
        CancellationToken cancellationToken)
    {
        var notificationId = queued.Id.Value;
        var queuedOrganizationId = queued.OrganizationId.Value;

        try
        {
            // Contexto POR FILA con el tenant LEÍDO DE LA FILA (jamás del cliente): el filtro
            // global de lectura y el interceptor fail-closed de escritura vuelven a validar.
            await using var context = new FixedfyDbContext(
                contextOptions, new FixedRowTenantContext(queuedOrganizationId));

            // Re-lectura tenant-scoped (segunda barrera): si la fila no pertenece al tenant
            // reclamado, no existe aquí y NADA se escribe (defensa contra filas corruptas).
            var notification = await context.Notifications
                .FirstOrDefaultAsync(candidate => candidate.Id == NotificationId.From(notificationId), cancellationToken);

            if (notification is null)
            {
                logger.LogWarning(
                    "Entrega omitida: la notificación {NotificationId} no es visible bajo el tenant reclamado por su fila (fila inconsistente); no se escribe nada.",
                    notificationId);
                return false;
            }

            if (notification.Status is not (NotificationStatus.Pending or NotificationStatus.Failed))
            {
                // Carrera con otra instancia (entregada en el ínterin) o fila en DLQ: no-op. Las
                // filas Failed SÍ se reprocesan (reintentos US-3; el agregado garantiza el techo:
                // Failed implica Attempts < MaxAttempts, el 3er fallo ya es Dead).
                return false;
            }

            // 1) Destinatario por JOIN (Membership × Users del tenant de la fila; usuarios
            //    anonimizados excluidos — RGPD: jamás se reactiva una dirección borrada).
            //    T3 (spec 009, D5): el join resuelve TAMBIÉN el PreferredLanguage del usuario
            //    (default «es») para la plantilla i18n del paso 3.
            var recipient = await ResolveRecipientAsync(
                context, notification.RecipientUserId, queuedOrganizationId, cancellationToken);

            if (recipient is null)
            {
                return await PersistFailureAsync(
                    context, notification, UnresolvedRecipientCode, clock.UtcNow, cancellationToken);
            }

            // 2) Reference para la plantilla: la resuelve el incidente tenant-scoped (la fila no
            //    la lleva salvo IncidentCreated — decisión T1). Inexistente/otro tenant/purgada
            //    por retención → fallo con código técnico (sin oráculo).
            var reference = await ResolveReferenceAsync(context, notification, cancellationToken);

            if (reference is null)
            {
                return await PersistFailureAsync(
                    context, notification, IncidentMissingCode, clock.UtcNow, cancellationToken);
            }

            // 3) Plantilla i18n (INTEGRACIÓN T3 COMPLETADA): el idioma es el PreferredLanguage del
            //    DESTINATARIO resuelto en el join (spec 009 US-3/D5); un valor VACÍO (dato
            //    legacy/corrupto que el Domain no permite) pliega al default configurado
            //    (Notification:EmailDelivery:DefaultLanguage, defecto «es»). El renderer valida la
            //    allowlist es/en y pliega valores desconocidos al default — un dato corrupto del
            //    perfil jamás rompe la entrega.
            string subject;
            string body;
            try
            {
                var language = string.IsNullOrWhiteSpace(recipient.PreferredLanguage)
                    ? deliveryOptions.Value.DefaultLanguage
                    : recipient.PreferredLanguage;
                (subject, body) = templates.Render(notification.Type, language, reference);
            }
            catch (InvalidOperationException)
            {
                // Fila de email con un tipo sin plantilla (dato corrupto/futuro tipo email sin
                // plantilla desplegada): fallo RECURRENTE — se registra como tal para que la
                // máquina lo lleve a Dead en lugar de dejar fila-veneno pendiente para siempre.
                return await PersistFailureAsync(
                    context, notification, TemplateMissingCode, clock.UtcNow, cancellationToken);
            }

            // 4) Envío (best-effort: un fallo jamás afecta a la respuesta HTTP del evento origen).
            try
            {
                await emailSender.SendAsync(
                    new Fixedfy.Application.Ports.EmailMessage(recipient.Email, subject, body),
                    cancellationToken);
            }
            catch (Exception exception)
            {
                // Sin PII: tipo de excepción + id técnico; JAMÁS el mensaje crudo (puede
                // arrastrar la dirección de destino).
                logger.LogWarning(
                    "Entrega de la notificación {NotificationId} fallida ({ExceptionType}); se registra el intento {Code}.",
                    notificationId, exception.GetType().Name, SmtpFailureCode);

                return await PersistFailureAsync(
                    context, notification, SmtpFailureCode, clock.UtcNow, cancellationToken);
            }

            var result = notification.MarkSent(clock.UtcNow);
            if (result.IsFailure)
            {
                logger.LogWarning(
                    "La notificación {NotificationId} no pudo marcarse como enviada ({ErrorCode}).",
                    notificationId, result.Error.Code);
                return false;
            }

            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception exception)
        {
            // Fallo de BD/transitorio: la fila queda Pending y el próximo tick reintenta (la
            // mutación vivía en el contexto por-fila ya liberado: sin estado residual).
            logger.LogWarning(
                "Entrega de la notificación {NotificationId} interrumpida ({ExceptionType}); la fila permanece pendiente.",
                notificationId, exception.GetType().Name);
            return false;
        }
    }

    /// <summary>Membership del destinatario EN la organización de la fila × Users activos no
    /// anonimizados (el vínculo con el tenant ES la membership — patrón de <c>EfUserDirectory</c>).
    /// T3 (D5): devuelve TAMBIÉN el <c>User.PreferredLanguage</c> (default «es» en el modelo) para
    /// la plantilla i18n — el email del destinatario jamás se registra en el log (sin PII).</summary>
    private static async Task<ResolvedRecipient?> ResolveRecipientAsync(
        FixedfyDbContext context,
        UserId recipientUserId,
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        return await context.Memberships
            .Where(membership => (Guid)membership.UserId == recipientUserId.Value
                && (Guid)membership.OrganizationId == organizationId)
            .Join(
                context.Users.Where(user => !user.IsAnonymized),
                membership => membership.UserId,
                user => user.Id,
                (membership, user) => new ResolvedRecipient(user.Email.Value, user.PreferredLanguage))
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Proyección anónima del JOIN del destinatario (email + idioma preferido). Sin PII
    /// en logs: solo alimenta el envío y la selección de plantilla en memoria.</summary>
    private sealed record ResolvedRecipient(string Email, string? PreferredLanguage);

    /// <summary>Reference del incidente origen (tenant-scoped por el contexto de la fila, sin
    /// <c>IgnoreQueryFilters</c>); <see langword="null"/> si la incidencia no existe o fue purgada.</summary>
    private static async Task<string?> ResolveReferenceAsync(
        FixedfyDbContext context,
        Notification notification,
        CancellationToken cancellationToken)
    {
        if (notification.IncidentId is not { } incidentId)
        {
            return null;
        }

        // La fila ya viaja con PayloadRef cuando el evento la llevó (IncidentCreated); los demás
        // tipos la resuelven por el incidente (decisión T1). Nota: la reference de la fila es
        // fiable solo para su propio tipo; para Assigned (el único email de v1) SIEMPRE se
        // resuelve por lookup — coherente con la semántica de los datos.
        var incident = await context.Incidents
            .AsNoTracking()
            .FirstOrDefaultAsync(
                candidate => candidate.Id == Fixedfy.Domain.Ticketing.ValueObjects.IncidentId.From(incidentId),
                cancellationToken);

        return incident?.Reference.Value;
    }

    /// <summary>Registra el intento fallido (máquina de Domain: 3er fallo → Dead) y persiste.
    /// Siempre devuelve <see langword="false"/> (la fila NO se entregó este tick).</summary>
    private static async Task<bool> PersistFailureAsync(
        FixedfyDbContext context,
        Notification notification,
        string errorCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var result = notification.MarkFailed(errorCode, now);
        if (result.IsFailure)
        {
            return false;
        }

        await context.SaveChangesAsync(cancellationToken);
        return false;
    }

    /// <summary><see cref="ITenantContext"/> POR FILA: resuelve SIEMPRE el tenant leído de la
    /// propia fila en BD (jamás un valor del cliente). Permite que el filtro global y el
    /// <c>TenantWriteInterceptor</c> operen como diseñados, sin escape alguno.</summary>
    private sealed class FixedRowTenantContext(Guid organizationId) : ITenantContext
    {
        public Guid? TenantId => organizationId;
    }
}
