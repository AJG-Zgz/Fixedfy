namespace Fixedfy.Infrastructure.Notifications;

/// <summary>
/// Opciones del canal SMTP (AGENTS §7; README §7.1 claves <c>Smtp__Host</c>/<c>Smtp__Port</c>).
/// Se bindean SOLO desde configuración: <b>ninguna credencial vive en código ni en seed</b>
/// (AGENTS §3/§8). El stack de desarrollo usa MailHog (localhost:1025, sin TLS).
/// </summary>
/// <remarks>
/// <para>
/// <b>Fail-closed</b>: sin <see cref="Host"/> configurado el canal queda DESHABILITADO — el job
/// de entrega (<c>EmailNotificationDeliveryRunner</c>) no consume la cola (las filas NO se
/// marcan Failed: una configuración incompleta no es un fallo de entrega) y el
/// <see cref="SmtpEmailSender"/> lanza un error técnico si se le invoca sin configuración.
/// </para>
/// <para>
/// <b>Sin dependencia nueva</b> (AGENTS §9/licencia): la implementación usa
/// <c>System.Net.Mail.SmtpClient</c> del BCL (suficiente para SMTP sin adjuntos de la v1);
/// MailKit (MIT) queda como alternativa declarable en plan §9 si un día se necesitan adjuntos o
/// OAuth SASL.
/// </para>
/// </remarks>
public sealed class SmtpOptions
{
    /// <summary>Sección de configuración (claves planas <c>Smtp__*</c> del README §7.1).</summary>
    public const string SectionName = "Smtp";

    /// <summary>Host SMTP (p. ej. <c>mailhog</c> en el stack Docker, <c>localhost</c> en dev). Null/vacío = canal deshabilitado.</summary>
    public string? Host { get; set; }

    /// <summary>Puerto SMTP (MailHog: 1025). Por defecto 0 = explícito requerido al configurar Host.</summary>
    public int Port { get; set; }

    /// <summary>TLS implícito/wrapper sobre el puerto (SMTPS). STARTTLS no se fuerza en v1 (MailHog dev no lo usa).</summary>
    public bool EnableSsl { get; set; }

    /// <summary>Usuario SMTP, si el servidor exige autenticación (vacío = anónimo). SOLO configuración.</summary>
    public string? Username { get; set; }

    /// <summary>Contraseña SMTP, si aplica. SOLO configuración (env/KeyVault — jamás en código).</summary>
    public string? Password { get; set; }

    /// <summary>Dirección remitente única de la plataforma (p. ej. <c>noreply@fixedfy.test</c>). Obligatoria al enviar.</summary>
    public string? FromAddress { get; set; }

    /// <summary>Nombre visible del remitente (opcional).</summary>
    public string? FromName { get; set; }

    /// <summary>¿Está el canal suficientemente configurado para intentar envíos?</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Host)
        && !string.IsNullOrWhiteSpace(FromAddress);
}
