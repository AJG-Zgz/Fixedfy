using Fixedfy.Application.Ports;

namespace Fixedfy.Infrastructure.Tests.TestSupport;

/// <summary>
/// Fake de <see cref="IEmailSender"/> para los tests de notificaciones (spec 009 T2): registra
/// los mensajes entregados (dirección/asunto/cuerpo, sin PII persistida en BD) y falla las
/// primeras <see cref="FailuresRemaining"/> llamadas si se le pide (simulación de SMTP caído,
/// con mensaje técnico sin datos del usuario). El sender REAL (<c>SmtpEmailSender</c>) jamás se
/// instancia en tests (plan 009 §8).
/// </summary>
internal sealed class RecordingEmailSender : IEmailSender
{
    /// <summary>Mensajes entregados con éxito, en orden de llamada.</summary>
    public List<EmailMessage> SentMessages { get; } = [];

    /// <summary>Número de envíos fallidos simulados (fallo técnico inmediato).</summary>
    public int FailuresRemaining { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            throw new InvalidOperationException("SMTP no disponible (fallo simulado, sin PII).");
        }

        SentMessages.Add(message);
        return Task.CompletedTask;
    }
}
