namespace Fixedfy.Domain.Notification.ValueObjects;

/// <summary>
/// Estado de entrega de la notificación (spec 009, §5). Máquina cerrada:
/// <see cref="Pending"/> → <see cref="Sent"/> | <see cref="Failed"/>; <see cref="Failed"/> →
/// <see cref="Sent"/> (reintento exitoso) | <see cref="Failed"/> (reintento) | <see cref="Dead"/>
/// (3 fallos — DLQ, US-3); <see cref="Sent"/> y <see cref="Dead"/> son TERMINALES. La marca de
/// lectura NO es estado: vive en <c>ReadAt</c> (overlay sobre Sent in-app).
/// </summary>
public enum NotificationStatus
{
    /// <summary>En cola (email pendiente de entrega en T2).</summary>
    Pending = 0,

    /// <summary>Entregada (in-app nace aquí; email tras envío SMTP exitoso).</summary>
    Sent = 1,

    /// <summary>Intento de entrega fallido (con reintentos mientras Attempts &lt; Max).</summary>
    Failed = 2,

    /// <summary>DLQ: agotados los reintentos (3 fallos) o marcada manualmente — terminal.</summary>
    Dead = 3,
}
