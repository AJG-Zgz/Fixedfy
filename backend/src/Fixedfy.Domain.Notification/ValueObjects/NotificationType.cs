namespace Fixedfy.Domain.Notification.ValueObjects;

/// <summary>
/// Tipo de evento que originó la notificación (spec 009, D1). <b>Granularidad decidida</b>:
/// una entrada por (evento de Ticketing × significado de negocio), NO por estado origen/destino
/// completo de la máquina D5 de 007:
/// <list type="bullet">
/// <item><see cref="IncidentCreated"/> — el creador publicó la incidencia (aviso al asignado si
/// existe; D2).</item>
/// <item><see cref="IncidentAssigned"/> — asignación manual o round-robin (aviso al asignado,
/// in-app + email; D2/US-1).</item>
/// <item><see cref="IncidentStateResolved"/> — transición a Resolved (aviso a creador + asignado;
/// D2/US-2). <see cref="IncidentStateRejected"/> queda en el catálogo por la spec aprobada, pero
/// la máquina D5 de 007 NO tiene un estado Rejected (Open/InProgress/Resolved/Closed): es
/// INALCANZABLE hoy; el handler lo documenta como rama muerta defensiva.</item>
/// <item><see cref="IncidentStateRejected"/> — idem para un futuro estado de rechazo (reservado).</item>
/// <item><see cref="IncidentCommented"/> — comentario nuevo (aviso a creador + asignado, sin el
/// cuerpo — el evento no lo lleva y el agregado jamás lo almacenará: sin PII).</item>
/// <item><see cref="IncidentAttachmentAdded"/> — adjunto añadido (aviso al asignado si existe).</item>
/// </list>
/// Las demás transiciones (Open→InProgress, Resolved→Open, Resolved→Closed) NO generan
/// notificación: la política D2 no las declara (decisión documentada en los handlers).
/// Enum plano a propósito (no VO con catálogo cerrado): los valores no llevan comportamiento ni
/// validación de forma — la política de qué evento genera qué tipo vive en Application
/// (RecipientPolicy), y la persistencia usa la conversión numérica de EF (decisión: tipo simple
/// siguiendo la literatura del contexto; IncidentStatus es VO por su máquina de estados, aquí no
/// hay transiciones entre TIPOS).
/// </summary>
public enum NotificationType
{
    /// <summary>La incidencia fue creada (aviso al asignado si existe, D2).</summary>
    IncidentCreated = 0,

    /// <summary>La incidencia fue asignada (manual o round-robin) — in-app + email, D2/US-1.</summary>
    IncidentAssigned = 1,

    /// <summary>La incidencia llegó a Resolved — creador + asignado, D2/US-2.</summary>
    IncidentStateResolved = 2,

    /// <summary>Reservado (la máquina D5 de 007 no tiene estado Rejected hoy; inalcanzable).</summary>
    IncidentStateRejected = 3,

    /// <summary>Nuevo comentario (sin el cuerpo — sin PII), D2/US-2.</summary>
    IncidentCommented = 4,

    /// <summary>Adjunto añadido (sin nombre de fichero — sin PII), D2.</summary>
    IncidentAttachmentAdded = 5,
}
