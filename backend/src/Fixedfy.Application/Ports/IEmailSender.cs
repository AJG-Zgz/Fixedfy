namespace Fixedfy.Application.Ports;

/// <summary>
/// Mensaje de email SALIENTE (espec 009, US-3): la entrega de notificaciones construye el
/// asunto/cuerpo desde plantillas i18n y lo entrega por este puerto. SIN PII: el contenido ya
/// viene sin datos sensibles por diseño (solo <c>reference</c> + tipo de evento, 006-008).
/// </summary>
/// <param name="To">Dirección de destino (resuelta por join en la entrega; jamás persistida en
/// el agregado <c>Notification</c> ni logueada — PII, spec §6).</param>
/// <param name="Subject">Asunto ya localizado (plantilla es/en con placeholders sustituidos).</param>
/// <param name="Body">Cuerpo ya localizado (plantilla es/en con placeholders sustituidos).</param>
public sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>
/// Puerto transversal de envío de email (AGENTS §7: canales con implementación en
/// Infrastructure). Ubicación deliberada en <c>Fixedfy.Application/Ports</c> (como
/// <see cref="IQuotaGuard"/> o <see cref="ITenantContext"/>): cualquier bounded context puede
/// necesitar email sin conocer proveedores — la implementación SMTP vive en Infrastructure
/// (<c>SmtpEmailSender</c>, T2) y los tests la sustituyen por fakes (AGENTS §2, DIP).
/// </summary>
/// <remarks>
/// <para>
/// <b>El remitente (From) NO viaja en el mensaje</b>: es configuración del proveedor
/// (<c>Smtp:FromAddress</c>), única autoridad de identidad de envío de la plataforma.
/// </para>
/// <para>
/// <b>Best-effort</b>: los fallos de entrega SON de infraestructura y se traducen a la máquina
/// de estados del consumidor (<c>Notification.MarkFailed</c>, 3 fallos → Dead, US-3); el puerto
/// no define códigos de error de aplicación. Ningún método lanza errores que afecten a la
/// respuesta HTTP de una petición de usuario.
/// </para>
/// </remarks>
public interface IEmailSender
{
    /// <summary>Envía el mensaje. Lanza en fallo de entrega (el consumidor decide la política de reintentos).</summary>
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}
