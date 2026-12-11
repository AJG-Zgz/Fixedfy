namespace Fixedfy.Api.Contracts;

/// <summary>Cuerpo de <c>POST /api/v1/organizations</c> (anónimo; spec 003 US-1). Nullable a
/// propósito: un JSON incompleto produce <c>400 ValidationFailed</c>, no un fallo de enlace.</summary>
public sealed record ProvisionOrganizationRequest(
    string? OrganizationName,
    string? Slug,
    string? AdminEmail,
    string? AdminPassword);

/// <summary>
/// Respuesta 201 de <c>POST /api/v1/organizations</c> (kebab-case: <c>created-at</c>).
/// <b>SIN cabecera Location</b> (H10): la ruta <c>GET /organizations/{id}</c> no existe en MVP y
/// una Location colgante sería un defecto de contrato.
/// </summary>
public sealed record ProvisionOrganizationResponse(Guid Id, string Name, string Slug, DateTimeOffset CreatedAt);

/// <summary>Cuerpo de <c>POST /api/v1/users</c> (User:Invite; spec 003 US-5/D2).</summary>
public sealed record InviteUserRequest(string? Email, string? Role, string? InitialPassword);

/// <summary>
/// Respuesta 201 de invitación: <c>status</c> SIEMPRE <c>"invited"</c> (minúsculas, contrato §5)
/// y <c>password-change-required</c> en <c>true</c>.
/// </summary>
public sealed record InviteUserResponse(
    Guid Id,
    string Email,
    string Role,
    string Status,
    bool PasswordChangeRequired);

/// <summary>Cuerpo PARCIAL de <c>PATCH /api/v1/users/{id}</c>: exige al menos un campo (400 si
/// viene vacío, validador del comando). <c>status</c> en minúsculas del contrato (§5).</summary>
public sealed record ManageUserRequest(string? Status, string? Role);

/// <summary>Respuesta 200 del PATCH: usuario actualizado (status en minúsculas del contrato).</summary>
public sealed record ManageUserResponse(Guid Id, string Role, string Status, bool PasswordChangeRequired);

/// <summary>Fila de <c>GET /api/v1/users</c>: email visible SOLO al Admin de la propia org (§8).</summary>
public sealed record UserListItemResponse(
    Guid Id,
    string Email,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt);

/// <summary>Cuerpo de <c>POST /api/v1/me/change-password</c> (US-6). La identidad sale SOLO del
/// access token (<c>sub</c>); el cuerpo nunca la lleva.</summary>
public sealed record ChangeOwnPasswordRequest(string? CurrentPassword, string? NewPassword);
