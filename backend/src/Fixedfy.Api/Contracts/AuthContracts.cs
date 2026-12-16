namespace Fixedfy.Api.Contracts;

/// <summary>
/// Cuerpo de <c>POST /api/v1/auth/login</c> (spec 002). Nullable a propósito: un JSON incompleto debe
/// llegar al <c>ValidationBehavior</c> global como cadena vacía y producir <c>400 ValidationFailed</c>,
/// no un fallo de enlace opaco.
/// </summary>
public sealed record LoginRequest(string? Email, string? Password);

/// <summary>
/// Respuesta de login/refresh (spec 002 + 003 §5 + 004 §5). El refresh token NUNCA viaja en el
/// cuerpo: solo en la cookie httpOnly <c>refreshToken</c>. El JSON global kebab-case lo serializa
/// como <c>access-token</c>, <c>expires-in</c>, <c>password-change-required</c> y
/// <c>two-factor-required</c> (AGENTS.md §4; design §12; cambios aditivos, no breaking).
/// </summary>
/// <param name="AccessToken">JWT RS256 de acceso.</param>
/// <param name="ExpiresIn">Vida del access token en segundos (<c>Auth:AccessTokenMinutes</c> × 60).</param>
/// <param name="PasswordChangeRequired">
/// US-6 (spec 003): mientras el flag esté en <c>true</c>, todo endpoint autenticado salvo
/// <c>me/change-password</c> y <c>auth/refresh|logout</c> responde <c>403 PasswordChangeRequired</c>.
/// </param>
/// <param name="TwoFactorRequired">
/// US-2 (spec 004): SIEMPRE <c>false</c> en este cuerpo — con 2FA habilitada el login responde el
/// cuerpo reducido <see cref="TwoFactorChallengeResponse"/> (sin tokens ni cookie). El flag añade
/// el campo del contrato de spec §5 al flujo normal.
/// </param>
public sealed record AuthResponse(
    string AccessToken,
    int ExpiresIn,
    bool PasswordChangeRequired = false,
    bool TwoFactorRequired = false);

/// <summary>
/// US-2 (spec 004): cuerpo REDUCIDO del primer paso del login cuando el usuario tiene 2FA
/// habilitada: <c>{two-factor-required: true, two-factor-token, expires-in}</c>. SIN access token,
/// SIN refresh token y SIN cookie; la sesión real la emite <c>POST /api/v1/auth/2fa/verify</c> con
/// el mismo cuerpo que el login normal (H-05).
/// </summary>
/// <param name="TwoFactorToken">
/// Challenge opaco, de UN solo propósito y una sola vista (H-05: jamás en logs/auditoría), ligado
/// al usuario y TTL de <c>Auth:TwoFactorChallengeTtlSeconds</c> (5 min por defecto). Un login
/// nuevo lo invalida (máximo UN challenge activo, regla §6-1).
/// </param>
/// <param name="ExpiresIn">Vida del challenge en segundos.</param>
public sealed record TwoFactorChallengeResponse(bool TwoFactorRequired, string TwoFactorToken, int ExpiresIn);

/// <summary>Cuerpo de <c>POST /api/v1/auth/2fa/verify</c> (US-2). Nullable a propósito: el JSON
/// incompleto debe producir <c>400 ValidationFailed</c> del pipeline global, no un fallo opaco.</summary>
public sealed record TwoFactorVerifyRequest(string? TwoFactorToken, string? Code);

/// <summary>Cuerpo de <c>POST /api/v1/me/2fa/activate</c> y <c>.../recovery-codes/regenerate</c>.</summary>
public sealed record TwoFactorCodeRequest(string? Code);

/// <summary>Cuerpo de <c>POST /api/v1/me/2fa/disable</c> (US-5) y de <c>DELETE /api/v1/me</c> (US-7).</summary>
public sealed record TwoFactorDisableRequest(string? Password, string? Code);

/// <summary>
/// US-1: respuesta de <c>POST /api/v1/me/2fa/setup</c> — <c>{secret, otpauth-uri}</c>. Ambos
/// valores se muestran UNA VEZ: el secreto jamás vuelve al servidor y la URI otpauth (que lo
/// contiene) la consume el cliente para dibujar el QR; nunca se registran en logs/auditoría.
/// </summary>
public sealed record TwoFactorSetupResponse(string Secret, string OtpauthUri);

/// <summary>
/// US-1/US-4: bloque de códigos de recuperación en claro — se muestran UNA VEZ; en el servidor
/// solo persisten hashes. Tras esta respuesta no hay forma de volver a leerlos (solo regenerar).
/// </summary>
public sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);
