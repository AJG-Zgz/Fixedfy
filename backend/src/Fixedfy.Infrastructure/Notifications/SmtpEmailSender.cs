using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Notifications;

/// <summary>
/// Implementación del puerto transversal <c>IEmailSender</c> (spec 009, plan §1) sobre
/// <c>System.Net.Mail.SmtpClient</c> del BCL — SIN dependencia nueva (AGENTS §9: MailKit solo si
/// se necesitan adjuntos/OAuth; el email de notificaciones v1 es texto plano sin adjuntos).
/// Credenciales y remitente SOLO de configuración (<see cref="SmtpOptions"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Sin estado</b>: el <see cref="SmtpClient"/> se crea POR ENVÍO (no es thread-safe ni
/// reutilizable bajo concurrentes) y se libera al terminar — el registro como singleton es
/// seguro. Sin adjuntos y sin HTML en v1: asunto + cuerpo texto plano (plantillas i18n).
/// </para>
/// <para>
/// <b>Fail-closed</b>: sin Host/FromAddress configurados lanza error técnico ANTES de abrir
/// conexión (el job no debería invocarlo en ese estado — ver runner — y un fallo aquí se traduce
/// a <c>MarkFailed</c> con código técnico, jamás a un 500 de una petición de usuario).
/// </para>
/// <para>
/// <b>Sin PII en errores</b>: las excepciones del proveedor pueden arrastrar la dirección de
/// destino; el CONSUMIDOR solo registra el tipo de excepción y el código técnico
/// (<c>EmailDelivery.SmtpFailure</c>) — jamás el mensaje crudo con la dirección (spec §6).
/// </para>
/// </remarks>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options)
    : Fixedfy.Application.Ports.IEmailSender
{
    public async Task SendAsync(Fixedfy.Application.Ports.EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ValidateMessageShape(message);

        var smtp = options.Value;
        if (!smtp.IsConfigured)
        {
            throw new InvalidOperationException(
                "El canal SMTP no está configurado (Smtp:Host / Smtp:FromAddress ausentes): " +
                "el envío de email requiere la sección 'Smtp' de configuración.");
        }

        using var client = new System.Net.Mail.SmtpClient(smtp.Host, smtp.Port)
        {
            EnableSsl = smtp.EnableSsl,
            DeliveryMethod = System.Net.Mail.SmtpDeliveryMethod.Network,
        };

        if (!string.IsNullOrWhiteSpace(smtp.Username))
        {
            // Credenciales SOLO de configuración (env/KeyVault); jamás logueadas ni persistidas.
            client.Credentials = new System.Net.NetworkCredential(smtp.Username, smtp.Password);
        }

        using var mail = new System.Net.Mail.MailMessage
        {
            From = new System.Net.Mail.MailAddress(
                smtp.FromAddress!,
                string.IsNullOrWhiteSpace(smtp.FromName) ? null : smtp.FromName),
            Subject = message.Subject,
            Body = message.Body,
            BodyEncoding = System.Text.Encoding.UTF8,
            SubjectEncoding = System.Text.Encoding.UTF8,
            IsBodyHtml = false,
        };

        // La dirección de destino (PII) vive SOLO en el transporte: jamás en logs ni en BD.
        mail.To.Add(new System.Net.Mail.MailAddress(message.To));

        await client.SendMailAsync(mail, cancellationToken);
    }

    private static void ValidateMessageShape(Fixedfy.Application.Ports.EmailMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.To))
        {
            throw new InvalidOperationException("El mensaje no tiene destinatario (to vacío).");
        }

        if (string.IsNullOrWhiteSpace(message.Subject))
        {
            throw new InvalidOperationException("El mensaje no tiene asunto (subject vacío).");
        }

        if (string.IsNullOrWhiteSpace(message.Body))
        {
            throw new InvalidOperationException("El mensaje no tiene cuerpo (body vacío).");
        }
    }
}
