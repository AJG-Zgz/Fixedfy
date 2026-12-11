namespace Fixedfy.Api.Contracts;

/// <summary>
/// Cuerpo de <c>POST /api/v1/auth/login</c> (spec 002). Nullable a propósito: un JSON incompleto debe
/// llegar al <c>ValidationBehavior</c> global como cadena vacía y producir <c>400 ValidationFailed</c>,
/// no un fallo de enlace opaco.
/// </summary>
public sealed record LoginRequest(string? Email, string? Password);

/// <summary>
/// Respuesta de login/refresh (spec 002 + 003 §5). El refresh token NUNCA viaja en el cuerpo: solo
/// en la cookie httpOnly <c>refreshToken</c>. El JSON global kebab-case lo serializa como
/// <c>access-token</c>, <c>expires-in</c> y <c>password-change-required</c> (AGENTS.md §4; design
/// §12; cambio 003 aditivo, no breaking).
/// </summary>
/// <param name="AccessToken">JWT RS256 de acceso.</param>
/// <param name="ExpiresIn">Vida del access token en segundos (<c>Auth:AccessTokenMinutes</c> × 60).</param>
/// <param name="PasswordChangeRequired">
/// US-6 (spec 003): mientras el flag esté en <c>true</c>, todo endpoint autenticado salvo
/// <c>me/change-password</c> y <c>auth/refresh|logout</c> responde <c>403 PasswordChangeRequired</c>.
/// </param>
public sealed record AuthResponse(string AccessToken, int ExpiresIn, bool PasswordChangeRequired = false);
