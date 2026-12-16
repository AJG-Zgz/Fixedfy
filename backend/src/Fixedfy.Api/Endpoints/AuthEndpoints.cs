using System.Globalization;
using System.Security.Claims;
using Fixedfy.Api.Authorization;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Resources;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Common;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de autenticación (spec 002, tarea 3.1): login, refresh y logout sobre
/// <c>/api/v1/auth</c>. La capa Api solo traduce HTTP → comando y <c>Result</c> → ProblemDetails;
/// las reglas (lockout, rotación, revocación) viven en Application/Domain (AGENTS.md §2).
/// </summary>
/// <remarks>
/// <para>
/// El refresh token se transporta EXCLUSIVAMENTE en la cookie httpOnly <c>refreshToken</c>
/// (<c>Path=/api/v1/auth</c>, <c>Secure</c>, <c>SameSite=Strict</c>). Nunca se acepta por cuerpo ni
/// por cabecera, y nunca se devuelve en el JSON (spec 002; design §12).
/// </para>
/// <para>
/// La identidad de logout sale SOLO de los claims del access token validado (<c>sub</c> y
/// <c>tenant_id</c>); ningún identificador enviado por el cliente es autoridad (AGENTS.md §3/§15).
/// </para>
/// </remarks>
public static class AuthEndpoints
{
    /// <summary>Nombre de la cookie httpOnly que transporta el refresh token.</summary>
    public const string RefreshTokenCookieName = "refreshToken";

    /// <summary>Path de la cookie: el padre común de login/refresh/logout (tarea 3.2).</summary>
    public const string RefreshTokenCookiePath = "/" + ApiVersions.V1RoutePrefix + "/auth";

    /// <summary>Claim del access token con el identificador del usuario.</summary>
    public const string UserIdClaim = "sub";

    /// <summary>Claim del access token con la organización derivada de la membership.</summary>
    public const string TenantIdClaim = "tenant_id";

    /// <summary>
    /// Monta <c>POST /api/v1/auth/login</c>, <c>.../refresh</c> y <c>.../logout</c>.
    /// </summary>
    public static WebApplication MapAuthEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/auth")
            .WithTags("Auth");

        group.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .WithName("authLogin")
            .Accepts<LoginRequest>("application/json")
            .Produces<AuthResponse>(StatusCodes.Status200OK)
            .Produces<TwoFactorChallengeResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Spec 004 (US-2/H-12): segundo paso del login con 2FA. ANÓNIMO explícito (C-01: la
        // omisión es el defecto; la "autorización" la aporta el challenge opaco de un solo uso,
        // que es la credencial del comando). Sin políticas ni gates: no hay usuario autenticado
        // todavía, solo el token de challenge que el handler valida por BD.
        group.MapPost("/2fa/verify", VerifyTwoFactorAsync)
            .AllowAnonymous()
            .WithName("authTwoFactorVerify")
            .Accepts<TwoFactorVerifyRequest>("application/json")
            .Produces<AuthResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/refresh", RefreshAsync)
            .AllowAnonymous()
            // Matriz de exenciones (spec 004, S-01): exentos de AMBOS gates (aunque el endpoint es
            // anónimo y no consume política, se declara la postura del contrato).
            .SkipPasswordChangeGate()
            .SkipTwoFactorGate()
            .WithName("authRefresh")
            .Produces<AuthResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/logout", LogoutAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            // Matriz de exenciones (spec 004, S-01): cerrar sesión con password pendiente o sin 2FA
            // no puede quedar bloqueado (salir no agranda la superficie de ataque).
            .SkipPasswordChangeGate()
            .SkipTwoFactorGate()
            .WithName("authLogout")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        var command = new LoginCommand(
            request.Email ?? string.Empty,
            request.Password ?? string.Empty,
            ClientIp(httpContext),
            ClientUserAgent(httpContext));

        var result = await sender.Send(command, cancellationToken);
        if (result.IsFailure)
        {
            return await WriteProblemAsync(httpContext, result.Error, authOptions.Value);
        }

        // Spec 004 (US-2/H-05): rama 2FA del login. El comando devolvió tokens VACÍOS + challenge:
        // responde el cuerpo REDUCIDO del contrato sin tokens y sin cookie; la sesión real la
        // emite /auth/2fa/verify. El challenge jamás se registra (H-05) y sale UNA sola vez.
        if (result.Value.TwoFactorRequired)
        {
            return Results.Ok(new TwoFactorChallengeResponse(
                TwoFactorRequired: true,
                result.Value.TwoFactorToken!,
                result.Value.ChallengeExpiresIn));
        }

        AppendRefreshCookie(httpContext, result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Results.Ok(new AuthResponse(
            result.Value.AccessToken,
            ExpiresInSeconds(authOptions.Value),
            result.Value.PasswordChangeRequired,
            TwoFactorRequired: false));
    }

    /// <summary>
    /// US-2 (spec 004): segundo paso del login. El challenge opaco ES la credencial (AllowAnonymous
    /// explícito, C-01/H-12); el éxito emite la sesión COMPLETA de 002 — mismo cuerpo que el login
    /// sin 2FA (H-05) — más la cookie httpOnly de refresh. Los fallos van por
    /// <see cref="TenancyProblemWriter"/>: <c>401 TwoFactorTokenInvalid</c> uniforme (usado/expirado/
    /// ajeno/2FA desactivada, S-11), <c>400 TwoFactorCodeInvalid</c>, <c>403 TwoFactorLocked</c>
    /// (sin Retry-After: el challenge bloqueado no tiene TTL; se sale con un login nuevo) y
    /// <c>429 RateLimitExceeded</c> con <c>Retry-After</c> (ventana de verify, H-15).
    /// </summary>
    private static async Task<IResult> VerifyTwoFactorAsync(
        TwoFactorVerifyRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new VerifyTwoFactorCommand(
                request.TwoFactorToken ?? string.Empty,
                request.Code ?? string.Empty,
                ClientIp(httpContext),
                ClientUserAgent(httpContext)),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(
                httpContext,
                result.Error,
                result.Error == AuthErrors.RateLimitExceeded
                    ? TenancyProblemWriter.RetryAfterFrom(
                        authOptions.Value, authOptions.Value.RateLimitTwoFactorVerifyWindowMinutes)
                    : null);

            return Results.Empty;
        }

        AppendRefreshCookie(httpContext, result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Results.Ok(new AuthResponse(
            result.Value.AccessToken,
            ExpiresInSeconds(authOptions.Value),
            result.Value.PasswordChangeRequired,
            TwoFactorRequired: false));
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        // Único origen admitido del refresh token: la cookie. Ausente ⇒ cadena vacía, que el handler
        // traduce a AuthErrors.MissingRefreshToken (401).
        var refreshToken = httpContext.Request.Cookies[RefreshTokenCookieName] ?? string.Empty;

        var result = await sender.Send(
            new RefreshCommand(refreshToken, ClientIp(httpContext), ClientUserAgent(httpContext)),
            cancellationToken);

        if (result.IsFailure)
        {
            // Los tokens inservibles no deben quedarse en el cliente (spec 002, escenarios de expiración/reuso).
            if (result.Error == AuthErrors.RefreshExpired
                || result.Error == AuthErrors.TokenReused
                || result.Error == AuthErrors.InvalidRefreshToken)
            {
                DeleteRefreshCookie(httpContext);
            }

            return await WriteProblemAsync(httpContext, result.Error, authOptions.Value);
        }

        AppendRefreshCookie(httpContext, result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Results.Ok(new AuthResponse(
            result.Value.AccessToken,
            ExpiresInSeconds(authOptions.Value),
            result.Value.PasswordChangeRequired));
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        bool? all,
        CancellationToken cancellationToken)
    {
        // El usuario y el tenant salen EXCLUSIVAMENTE del token validado (AGENTS.md §3/§15).
        if (!TryGetUserId(httpContext.User, out var userId))
        {
            DeleteRefreshCookie(httpContext);
            return await WriteProblemAsync(httpContext, AuthErrors.InvalidCredentials, authOptions.Value);
        }

        var result = await sender.Send(
            new LogoutCommand(
                httpContext.Request.Cookies[RefreshTokenCookieName],
                all ?? false,
                userId,
                TryGetTenantId(httpContext.User),
                ClientIp(httpContext)),
            cancellationToken);

        DeleteRefreshCookie(httpContext);

        return result.IsFailure
            ? await WriteProblemAsync(httpContext, result.Error, authOptions.Value)
            : Results.NoContent();
    }

    /// <summary>
    /// Traduce un fallo de autenticación a <c>application/problem+json</c> con extensión
    /// <c>code</c> (nombre corto), <c>detail</c> localizado y los extras de lockout/rate limit.
    /// </summary>
    private static async Task<IResult> WriteProblemAsync(
        HttpContext httpContext,
        Error error,
        AuthOptions authOptions)
    {
        var statusCode = StatusCodeFor(error);
        var code = ShortCode(error);

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Detail = LocalizedDetail(code, httpContext),
        };

        problem.Extensions["code"] = code;

        if (error == AuthErrors.AccountLocked)
        {
            // El cliente puede reintentar cuando expire la ventana de lockout (segundos > 0).
            problem.Extensions["retry-after-seconds"] =
                Math.Max(1, authOptions.LockoutWindowMinutes) * 60;
        }

        if (error == AuthErrors.RateLimitExceeded)
        {
            httpContext.Response.Headers.RetryAfter =
                (Math.Max(1, authOptions.RateLimitWindowMinutes) * 60).ToString(CultureInfo.InvariantCulture);
        }

        var context = new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
        };

        // Rellena el título genérico localizado por código HTTP y la correlación; el detail de auth
        // (ya presente) sobrevive porque Customize solo completa campos vacíos (tarea 3.3).
        ProblemDetailsSetup.Customize(context);
        problem.Title ??= ReasonPhrases.GetReasonPhrase(statusCode);

        httpContext.Response.StatusCode = statusCode;
        await httpContext.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(context);

        return Results.Empty;
    }

    private static int StatusCodeFor(Error error)
    {
        if (error == AuthErrors.AccountLocked || error == AuthErrors.NoActiveMembership)
        {
            return StatusCodes.Status403Forbidden;
        }

        if (error == AuthErrors.RateLimitExceeded)
        {
            return StatusCodes.Status429TooManyRequests;
        }

        if (error == AuthErrors.RateLimiterUnavailable)
        {
            return StatusCodes.Status503ServiceUnavailable;
        }

        return StatusCodes.Status401Unauthorized;
    }

    /// <summary>Código corto del contrato (<c>Auth.InvalidCredentials</c> → <c>InvalidCredentials</c>).</summary>
    private static string ShortCode(Error error)
        => error.Code.StartsWith("Auth.", StringComparison.Ordinal)
            ? error.Code["Auth.".Length..]
            : error.Code;

    private static string? LocalizedDetail(string code, HttpContext httpContext)
        => AuthTexts.TryGetDetail(code, AuthTexts.UICultureOf(httpContext), out var detail)
            ? detail
            : null;

    private static int ExpiresInSeconds(AuthOptions authOptions)
        => Math.Max(1, authOptions.AccessTokenMinutes) * 60;

    private static void AppendRefreshCookie(HttpContext httpContext, string token, DateTimeOffset expiresAt)
        => httpContext.Response.Cookies.Append(RefreshTokenCookieName, token, BuildCookieOptions(expiresAt));

    /// <summary>
    /// Borra la cookie de refresh con la MISMA opciones de emisión (path/httpOnly/secure). Internal:
    /// <c>DELETE /api/v1/me</c> (spec 004 US-7) la limpia al anonimizar la cuenta (sesiones revocadas;
    /// el token residual no debe quedar en el cliente).
    /// </summary>
    internal static void DeleteRefreshCookie(HttpContext httpContext)
        => httpContext.Response.Cookies.Delete(RefreshTokenCookieName, BuildCookieOptions());

    private static CookieOptions BuildCookieOptions(DateTimeOffset? expiresAt = null) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = RefreshTokenCookiePath,
        Expires = expiresAt,
        IsEssential = true,
    };

    private static string? ClientIp(HttpContext httpContext)
        => httpContext.Connection.RemoteIpAddress?.ToString();

    /// <summary>
    /// Truncado EN ORIGEN (CO-011, tarea 8.5): el user-agent nunca supera la longitud de la
    /// columna (<c>RefreshTokens.UserAgent</c>, 512); una cabecera forzada más larga no debe
    /// producir un 500 por desbordamiento en login/refresh.
    /// </summary>
    public const int MaxUserAgentLength = 512;

    private static string? ClientUserAgent(HttpContext httpContext)
    {
        var userAgent = httpContext.Request.Headers.UserAgent.ToString();
        if (userAgent.Length > MaxUserAgentLength)
        {
            userAgent = userAgent[..MaxUserAgentLength];
        }

        return string.IsNullOrWhiteSpace(userAgent) ? null : userAgent;
    }

    private static bool TryGetUserId(ClaimsPrincipal principal, out Guid userId)
        => Guid.TryParse(principal.FindFirst(UserIdClaim)?.Value, out userId) && userId != Guid.Empty;

    private static Guid? TryGetTenantId(ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirst(TenantIdClaim)?.Value, out var tenantId) && tenantId != Guid.Empty
            ? tenantId
            : null;
}
