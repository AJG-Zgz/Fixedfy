using Fixedfy.Api.Authorization;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tenancy;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Common;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de gestión de 2FA del PROPIO usuario (spec 004, US-1/US-4/US-5 sobre
/// <c>/api/v1/me/2fa</c>). La capa Api solo traduce HTTP → comando y <c>Result</c> →
/// ProblemDetails (AGENTS §2): las reglas (pendiente/confirmado/códigos de recuperación/
/// obligatoriedad del admin) viven en Domain/Application.
/// </summary>
/// <remarks>
/// <para>
/// <b>Self-service estricto</b>: el actor sale EXCLUSIVAMENTE del access token validado
/// (<c>sub</c>); ningún identificador del cuerpo es autoridad (AGENTS.md §3/§15). No existe
/// parámetro de usuario.
/// </para>
/// <para>
/// <b>Exención de gate</b> (matriz S-01/H-03): los cuatro endpoints declaran SOLO
/// <see cref="SkipTwoFactorGateMetadata"/> — con 2FA obligatoria el admin debe poder enrolarse sin
/// tenerla; el gate de primer cambio de contraseña los sigue bloqueando (precedencia D7: con
/// password pendiente responden <c>403 PasswordChangeRequired</c>).
/// </para>
/// <para>
/// Los valores sensibles (<c>secret</c>, <c>otpauth-uri</c>, <c>recovery-codes</c>) se muestran UNA
/// sola vez y jamás se registran en logs/auditoría (H-14).
/// </para>
/// </remarks>
public static class TwoFactorEndpoints
{
    /// <summary>Monta <c>POST /api/v1/me/2fa/setup|activate|recovery-codes/regenerate|disable</c>.</summary>
    public static WebApplication MapTwoFactorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/me/2fa")
            .WithTags("Me");

        // US-1 paso 1: {secret, otpauth-uri} de una sola vista. 409 si ya está habilitado.
        group.MapPost("/setup", SetupAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .SkipTwoFactorGate()
            .WithName("TwoFactorSetup")
            .Produces<TwoFactorSetupResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // US-1 paso 2: confirma el enrolamiento con un código TOTP y emite el bloque de
        // códigos de recuperación (una sola vista). 409 si no hay enrolamiento pendiente.
        group.MapPost("/activate", ActivateAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .SkipTwoFactorGate()
            .WithName("TwoFactorActivate")
            .Accepts<TwoFactorCodeRequest>("application/json")
            .Produces<RecoveryCodesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // US-4: regenera el bloque (el anterior queda inválido); exige un segundo factor válido.
        group.MapPost("/recovery-codes/regenerate", RegenerateAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .SkipTwoFactorGate()
            .WithName("TwoFactorRegenerateRecoveryCodes")
            .Accepts<TwoFactorCodeRequest>("application/json")
            .Produces<RecoveryCodesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // US-5: desactiva (verifica password + segundo factor). 409 TwoFactorMandatory para el
        // admin activo (regla de dominio H-11, resuelta por BD en el comando).
        group.MapPost("/disable", DisableAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .SkipTwoFactorGate()
            .WithName("TwoFactorDisable")
            .Accepts<TwoFactorDisableRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> SetupAsync(
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            await WriteProblemAsync(
                httpContext,
                AuthErrors.InvalidCredentials,
                authOptions.Value.RateLimitTwoFactorSetupWindowMinutes);
            return Results.Empty;
        }

        var result = await sender.Send(
            new BeginTwoFactorSetupCommand(
                userId,
                HttpContextIpContext.Ip(httpContext),
                HttpContextIpContext.UserAgent(httpContext)),
            cancellationToken);

        if (result.IsFailure)
        {
            await WriteProblemAsync(
                httpContext,
                result.Error,
                authOptions.Value.RateLimitTwoFactorSetupWindowMinutes);
            return Results.Empty;
        }

        return Results.Ok(new TwoFactorSetupResponse(result.Value.Secret, result.Value.OtpauthUri));
    }

    private static async Task<IResult> ActivateAsync(
        TwoFactorCodeRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            await WriteProblemAsync(
                httpContext,
                AuthErrors.InvalidCredentials,
                authOptions.Value.RateLimitTwoFactorActivateWindowMinutes);
            return Results.Empty;
        }

        var result = await sender.Send(
            new ActivateTwoFactorCommand(
                userId,
                request.Code ?? string.Empty,
                HttpContextIpContext.Ip(httpContext),
                HttpContextIpContext.UserAgent(httpContext)),
            cancellationToken);

        if (result.IsFailure)
        {
            await WriteProblemAsync(
                httpContext,
                result.Error,
                authOptions.Value.RateLimitTwoFactorActivateWindowMinutes);
            return Results.Empty;
        }

        return Results.Ok(new RecoveryCodesResponse(result.Value.Codes));
    }

    private static async Task<IResult> RegenerateAsync(
        TwoFactorCodeRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            await WriteProblemAsync(
                httpContext,
                AuthErrors.InvalidCredentials,
                authOptions.Value.RateLimitTwoFactorRegenerateWindowMinutes);
            return Results.Empty;
        }

        var result = await sender.Send(
            new RegenerateRecoveryCodesCommand(
                userId,
                request.Code ?? string.Empty,
                HttpContextIpContext.Ip(httpContext),
                HttpContextIpContext.UserAgent(httpContext)),
            cancellationToken);

        if (result.IsFailure)
        {
            await WriteProblemAsync(
                httpContext,
                result.Error,
                authOptions.Value.RateLimitTwoFactorRegenerateWindowMinutes);
            return Results.Empty;
        }

        return Results.Ok(new RecoveryCodesResponse(result.Value.Codes));
    }

    private static async Task<IResult> DisableAsync(
        TwoFactorDisableRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(httpContext, out var userId))
        {
            await WriteProblemAsync(
                httpContext,
                AuthErrors.InvalidCredentials,
                authOptions.Value.RateLimitTwoFactorDisableWindowMinutes);
            return Results.Empty;
        }

        var result = await sender.Send(
            new DisableTwoFactorCommand(
                userId,
                request.Password ?? string.Empty,
                request.Code,
                HttpContextIpContext.Ip(httpContext),
                HttpContextIpContext.UserAgent(httpContext)),
            cancellationToken);

        if (result.IsFailure)
        {
            await WriteProblemAsync(
                httpContext,
                result.Error,
                authOptions.Value.RateLimitTwoFactorDisableWindowMinutes);
            return Results.Empty;
        }

        return Results.NoContent();
    }

    /// <summary>
    /// ProblemDetails con el mismo mapa que el resto de endpoints tenancy. Con
    /// <c>Auth.RateLimitExceeded</c> añade la cabecera <c>Retry-After</c> con la ventana de la
    /// partición del endpoint (H-15: setup/activate/regenerate/disable tienen ventanas distintas).
    /// </summary>
    private static async Task WriteProblemAsync(
        HttpContext httpContext,
        Error error,
        int rateLimitWindowMinutes)
    {
        await TenancyProblemWriter.WriteAsync(
            httpContext,
            error,
            error == AuthErrors.RateLimitExceeded
                ? TimeSpan.FromMinutes(Math.Max(1, rateLimitWindowMinutes))
                : null);
    }

    private static bool TryGetUserId(HttpContext httpContext, out Guid userId)
        => Guid.TryParse(httpContext.User.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out userId)
            && userId != Guid.Empty;
}
