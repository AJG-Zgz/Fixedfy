namespace Fixedfy.Domain.Notification.ValueObjects;

/// <summary>
/// Canal de entrega de la notificación (spec 009, §5). Una fila por canal: el in-app y el email
/// de un mismo aviso son DOS filas independientes con su propio ciclo de vida (el email nace
/// Pending y lo entrega T2; el in-app nace entregado — decisión documentada en
/// <see cref="Notification"/>).
/// </summary>
public enum NotificationChannel
{
    /// <summary>Feed in-app del usuario (entrega LOCAL en el momento de la escritura).</summary>
    InApp = 0,

    /// <summary>Email vía <c>SmtpEmailSender</c> (T2); entrega BEST-EFFORT post-commit (US-3).</summary>
    Email = 1,
}
