namespace Fixedfy.Api.Contracts;

/// <summary>
/// Item del feed de notificaciones (spec 009, §4 US-4): kebab-case del
/// <see cref="Fixedfy.Api.Setup.JsonSetup"/> global. Campos EXACTOS del read model
/// <c>NotificationListItem</c> de Application (Api no inventa datos): <c>type</c>,
/// <c>channel</c> y <c>status</c> viajan como STRINGS kebab-case del nombre del enum de Domain
/// (<c>incident-assigned</c>/<c>in-app</c>/<c>sent</c> — presentación de Api, decisión T3 para el
/// consumo del web; los valores numéricos jamás salen del backend). El feed es SIEMPRE in-app
/// (decisión T1): <c>channel</c> se expone por fidelidad al contrato de la spec.
/// <c>reference</c> solo la lleva <c>incident-created</c> (payload mínimo — el resto de tipos no
/// la traen); <c>title</c> de la spec §4 NO existe en el read model (T1: payload sin PII ni
/// contenido) y por tanto no se expone. Sin PII: solo ids, tipos, reference y marcas de tiempo.
/// </summary>
/// <param name="Id">Identificador de la notificación (para <c>POST …/read</c>).</param>
/// <param name="Type">Tipo del evento origen (string kebab del enum <c>NotificationType</c>).</param>
/// <param name="Channel">Canal (string kebab del enum <c>NotificationChannel</c>; el feed es in-app).</param>
/// <param name="IncidentId">Guid opaco del incidente origen, si aplica.</param>
/// <param name="Reference">Reference del incidente cuando el evento la llevó (solo <c>incident-created</c>).</param>
/// <param name="Status">Estado de entrega (string kebab del enum <c>NotificationStatus</c>).</param>
/// <param name="ReadAt">Marca de lectura (null = no leída → badge).</param>
/// <param name="OccurredAt">Instante del evento origen (orden del feed: DESC).</param>
public sealed record NotificationItemResponse(
    Guid Id,
    string Type,
    string Channel,
    Guid? IncidentId,
    string? Reference,
    string Status,
    DateTimeOffset? ReadAt,
    DateTimeOffset OccurredAt);

/// <summary>
/// Cuerpo de <c>GET /api/v1/notifications</c> (US-4): la página + <c>page</c>/<c>page-size</c>
/// (el total EXACTO viaja SOLO en la cabecera <c>X-Total-Count</c> — convención del roadmap §4,
/// patrón del board de incidencias).
/// </summary>
public sealed record NotificationListResponse(
    IReadOnlyList<NotificationItemResponse> Items,
    int Page,
    int PageSize);

/// <summary>Cuerpo de <c>GET /api/v1/notifications/unread-count</c> (US-4): base del badge de la campana.</summary>
public sealed record UnreadCountResponse(int Count);

/// <summary>
/// Cuerpo de <c>PATCH /api/v1/me</c> (spec 009, D5 — perfil propio): hoy el único campo es
/// <c>preferred-language</c> (allowlist es/en; la regla vive en Domain
/// <c>User.UpdatePreferredLanguage</c>, el validador FluentValidation anticipa la forma → 400).
/// Nullable a propósito: JSON incompleto → <c>400 ValidationFailed</c>, no fallo de enlace.
/// </summary>
public sealed record UpdateOwnProfileRequest(string? PreferredLanguage);
