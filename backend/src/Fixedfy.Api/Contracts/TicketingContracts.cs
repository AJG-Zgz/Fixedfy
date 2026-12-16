namespace Fixedfy.Api.Contracts;

/// <summary>Cuerpo de <c>POST /api/v1/categories</c> (Tenant:Configure; spec 005 US-3).
/// Nullable a propósito: un JSON incompleto produce <c>400 ValidationFailed</c>, no un fallo de
/// enlace. La unicidad y el límite los aplican Application/Domain.</summary>
public sealed record CreateCategoryRequest(string? Name, string? Description);

/// <summary>
/// Cuerpo PARCIAL de <c>PATCH /api/v1/categories/{id}</c> (spec 005 US-4): <c>null</c> =
/// campo no presente; un cuerpo sin NINGÚN campo aplicable es <c>400 ValidationFailed</c>
/// (validador del comando). <c>description: ""</c> LIMPIA la descripción (decisión D2); no
/// existe borrado físico: la "eliminación" es <c>is-active: false</c>.
/// </summary>
public sealed record UpdateCategoryRequest(string? Name, string? Description, bool? IsActive);

/// <summary>
/// Fila de <c>GET /api/v1/categories</c> y cuerpo de 201/200 (kebab-case del JsonSetup global:
/// <c>is-active</c>, <c>created-at</c>). Incluye las entradas INACTIVAS (US-2: la lista del
/// tenant es completa; el filtrado de formularios de 006 lo hace el consumidor).
/// </summary>
public sealed record CategoryResponse(
    Guid Id,
    string Name,
    string? Description,
    bool IsActive,
    DateTimeOffset CreatedAt);

/// <summary>Cuerpo de <c>POST /api/v1/priorities</c> (Tenant:Configure; spec 005 US-3).
/// <c>sort-order</c> válido 1..100 (regla de dominio 4; VO <c>SortOrder</c>).</summary>
public sealed record CreatePriorityRequest(string? Name, int? SortOrder);

/// <summary>
/// Cuerpo PARCIAL de <c>PATCH /api/v1/priorities/{id}</c> (spec 005 US-4): <c>null</c> =
/// no presente; cuerpo sin campos aplicables ⇒ <c>400 ValidationFailed</c>. <c>sort-order</c>
/// presente SIEMPRE es válido 1..100 (no hay "vaciar" un orden).
/// </summary>
public sealed record UpdatePriorityRequest(string? Name, int? SortOrder, bool? IsActive);

/// <summary>
/// Fila de <c>GET /api/v1/priorities</c> y cuerpo de 201/200 (kebab-case: <c>sort-order</c>,
/// <c>is-active</c>, <c>created-at</c>). Lista completa del tenant (US-2).
/// </summary>
public sealed record PriorityResponse(
    Guid Id,
    string Name,
    int SortOrder,
    bool IsActive,
    DateTimeOffset CreatedAt);
