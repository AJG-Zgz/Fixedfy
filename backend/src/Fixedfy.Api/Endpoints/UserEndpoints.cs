using System.Globalization;
using System.Security.Claims;
using Fixedfy.Api.Authorization;
using Fixedfy.Api.Contracts;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Queries;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de tenancy — usuarios y cambio de contraseña propia (spec 003, US-5/US-6). Api solo
/// traduce HTTP ↔ comandos/queries y <c>Result</c> → ProblemDetails: la autorización la aplican
/// las políticas por permiso (AGENTS §13: los handlers re-verifican), el aislamiento vive en
/// repos+convención y las reglas en Application/Domain.
/// </summary>
/// <remarks>
/// <para>
/// <b>Paginación</b> (F-06): <c>page</c>/<c>pageSize</c> opcionales (defecto 1/20).
/// <c>pageSize</c> mayor que el techo de 100 se CLAMPEA (evita la extracción completa del tenant
/// en una petición); no numéricos o &lt; 1 ⇒ <c>400 ValidationFailed</c>.
/// </para>
/// <para>
/// El <c>tenant</c> y el <c>actor</c> salen EXCLUSIVAMENTE de los claims del access token
/// validado; ningún identificador del cuerpo/query es autoridad (AGENTS.md §3/§15).
/// </para>
/// </remarks>
public static class UserEndpoints
{
    /// <summary>Techo del <c>pageSize</c> (F-06, spec §5).</summary>
    public const int MaxPageSize = 100;

    /// <summary>Tamaño de página por defecto.</summary>
    public const int DefaultPageSize = 20;

    /// <summary>Monta <c>/api/v1/users</c> y <c>/api/v1/me/change-password</c>.</summary>
    public static WebApplication MapUserEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var users = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/users")
            .WithTags("Users");

        users.MapGet("", ListAsync)
            .RequireAuthorization(Fixedfy.Application.Identity.Authorization.Permissions.UserList)
            .WithName("listUsers")
            .Produces<IReadOnlyList<UserListItemResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        users.MapPost("", InviteAsync)
            .RequireAuthorization(Fixedfy.Application.Identity.Authorization.Permissions.UserInvite)
            .WithName("inviteUser")
            .Accepts<InviteUserRequest>("application/json")
            .Produces<InviteUserResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        users.MapPatch("/{id:guid}", ManageAsync)
            .RequireAuthorization(Fixedfy.Application.Identity.Authorization.Permissions.UserManage)
            .WithName("manageUser")
            .Accepts<ManageUserRequest>("application/json")
            .Produces<ManageUserResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        var me = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/me")
            .WithTags("Me");

        // US-6/H6: UNO de los tres endpoints exentos del gate (metadata explícita; todo endpoint
        // autenticado sin exención ni política queda bloqueado mientras el flag siga en true).
        me.MapPost("/change-password", ChangeOwnPasswordAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            // Matriz de exenciones (spec 004, S-01): exento de AMBOS gates — cambiar la contraseña
            // precede al enrolamiento de 2FA (evita el deadlock del admin invitado).
            .SkipPasswordChangeGate()
            .SkipTwoFactorGate()
            .WithName("changeOwnPassword")
            .Accepts<ChangeOwnPasswordRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // US-6 (spec 004): export RGPD del propio titular. Exento SOLO del gate de 2FA (S-01):
        // con password pendiente el gate de contraseña responde 403 PasswordChangeRequired.
        me.MapGet("/export", ExportMyDataAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .SkipTwoFactorGate()
            .WithName("exportOwnData")
            .Produces<PersonalDataExport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // US-7 (spec 004): supresión de la cuenta del propio actor (RGPD). Exento SOLO del gate de
        // 2FA (S-01); 422 LastActiveAdmin protege al último administrador activo (H-17).
        me.MapDelete("", DeleteMyAccountAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .SkipTwoFactorGate()
            .WithName("deleteOwnAccount")
            .Accepts<TwoFactorDisableRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Spec 009 (D5/T3): actualización del perfil PROPIO (hoy el único campo es
        // preferred-language, allowlist es/en — la regla vive en Domain
        // User.UpdatePreferredLanguage; el validador FluentValidation anticipa la forma → 400).
        // Con las MISMA política "autenticado" que el resto de me/* (sin gate de exención: el
        // perfil no necesita levantar el cambio de contraseña ni el 2FA — mantener el gate es el
        // defecto seguro de la matriz S-01).
        me.MapPatch("", UpdateMyProfileAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("updateOwnProfile")
            .Accepts<UpdateOwnProfileRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        return app;
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantAndActor(httpContext.User, out var tenantId, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        if (!TryParsePagination(httpContext, out var page, out var pageSize))
        {
            return Results.Empty; // el 400 ya fue escrito
        }

        var result = await sender.Send(
            new ListUsersQuery(
                tenantId,
                actorId,
                httpContext.Request.Query["status"].FirstOrDefault(),
                httpContext.Request.Query["role"].FirstOrDefault(),
                page,
                pageSize),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        httpContext.Response.Headers["X-Total-Count"] =
            result.Value.TotalCount.ToString(CultureInfo.InvariantCulture);

        return Results.Ok(result.Value.Items
            .Select(item => new UserListItemResponse(
                item.UserId,
                item.Email,
                item.Role,
                item.Status.ToLowerInvariant(),
                item.CreatedAt,
                item.ActivatedAt))
            .ToList());
    }

    private static async Task<IResult> InviteAsync(
        InviteUserRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantAndActor(httpContext.User, out var tenantId, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(
            new InviteUserCommand(
                tenantId,
                actorId,
                request.Email ?? string.Empty,
                request.Role ?? string.Empty,
                request.InitialPassword ?? string.Empty,
                httpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        // 201 + Location /api/v1/users/{id} (contrato §5). El email del cuerpo es el input del
        // propio Admin de la misma organización (§8: contacto, no secreto; nunca PII en logs).
        return Results.Created(
            $"/{ApiVersions.V1RoutePrefix}/users/{result.Value.UserId}",
            new InviteUserResponse(
                result.Value.UserId,
                request.Email ?? string.Empty,
                result.Value.Role,
                "invited",
                result.Value.PasswordChangeRequired));
    }

    private static async Task<IResult> ManageAsync(
        Guid id,
        ManageUserRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantAndActor(httpContext.User, out var tenantId, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        var result = await sender.Send(
            new ManageUserCommand(
                tenantId,
                actorId,
                id,
                request.Status,
                request.Role,
                httpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.Ok(new ManageUserResponse(
            result.Value.UserId,
            result.Value.Role,
            result.Value.Status.ToLowerInvariant(),
            result.Value.PasswordChangeRequired));
    }

    /// <summary>
    /// Spec 009 (D5/T3): actualiza el perfil PROPIO (hoy <c>preferred-language</c>, allowlist
    /// es/en). El usuario sale SOLO del access token validado (patrón me/*, AGENTS §15): no
    /// existe parámetro de usuario. La regla vive en Domain
    /// (<see cref="Fixedfy.Domain.Identity.User.UpdatePreferredLanguage"/>, allowlist como
    /// invariante); el validador FluentValidation del comando anticipa la forma → 400
    /// ValidationFailed y el handler re-valida por el agregado (segunda barrera defensiva).
    /// </summary>
    private static async Task<IResult> UpdateMyProfileAsync(
        UpdateOwnProfileRequest request,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        // El usuario sale SOLO del access token validado (patrón me/*).
        if (!Guid.TryParse(httpContext.User.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out var userId)
            || userId == Guid.Empty)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.InvalidCredentials);
            return Results.Empty;
        }

        var result = await sender.Send(
            new UpdateOwnProfileCommand(userId, request.PreferredLanguage),
            cancellationToken);

        if (result.IsFailure)
        {
            // 401 InvalidCredentials (defensa: sub del token sin usuario en BD) y 400
            // User.InvalidPreferredLanguage (defensa del Domain: forma → ValidationFailed).
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ChangeOwnPasswordAsync(
        ChangeOwnPasswordRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        // El usuario sale SOLO del access token validado (patrón logout, AGENTS §3/§15).
        if (!Guid.TryParse(httpContext.User.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out var userId)
            || userId == Guid.Empty)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.InvalidCredentials);
            return Results.Empty;
        }

        var result = await sender.Send(
            new ChangeOwnPasswordCommand(
                userId,
                request.CurrentPassword ?? string.Empty,
                request.NewPassword ?? string.Empty,
                httpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(
                httpContext,
                result.Error,
                result.Error == TenancyErrors.RateLimitExceeded
                    ? TenancyProblemWriter.RetryAfterFrom(
                        authOptions.Value, authOptions.Value.RateLimitChangePasswordWindowMinutes)
                    : null);

            return Results.Empty;
        }

        return Results.NoContent();
    }

    /// <summary>
    /// US-6 (spec 004): exporta los datos personales del PROPIO titular. El comando compone el
    /// modelo (Application) y Api monta la DESCARGA: <c>Content-Disposition: attachment;
    /// filename=fixedfy-data-YYYYMMDD.json</c> con la fecha UTC del reloj del host (IDateTimeProvider,
    /// AGENTS §4). S-09: el único efecto observable es el audit <c>AccountExported</c> (sin el
    /// contenido, AuditingBehavior); sin secretos ni hashes en el cuerpo (H-16).
    /// </summary>
    private static async Task<IResult> ExportMyDataAsync(
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        IDateTimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(httpContext.User.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out var userId)
            || userId == Guid.Empty)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.InvalidCredentials);
            return Results.Empty;
        }

        var result = await sender.Send(
            new ExportMyDataCommand(
                userId,
                httpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(
                httpContext,
                result.Error,
                result.Error == AuthErrors.RateLimitExceeded
                    ? TenancyProblemWriter.RetryAfterFrom(
                        authOptions.Value, authOptions.Value.RateLimitExportWindowMinutes)
                    : null);

            return Results.Empty;
        }

        // Descarga como adjunto con nombre determinista por día UTC (contrato US-6).
        httpContext.Response.Headers.ContentDisposition =
            $"attachment; filename=fixedfy-data-{clock.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.json";

        return Results.Ok(result.Value);
    }

    /// <summary>
    /// US-7 (spec 004): supresión RGPD de la cuenta PROPIA. El actor sale SOLO del token
    /// (self-service estricto: no existe parámetro de usuario, AGENTS §15); el 422 LastActiveAdmin
    /// (invariante H-17, resuelto en Application por BD) llega SIN mutar nada. En 204 se revocan las
    /// sesiones y se limpia la cookie de refresh residual (el token no debe quedarse en el cliente).
    /// </summary>
    private static async Task<IResult> DeleteMyAccountAsync(
        // DELETE no infiere cuerpo (RequestDelegateFactory solo infiere POST/PUT/PATCH): marcado
        // explícito para que la construcción de rutas no rompa el arranque del host.
        [FromBody] TwoFactorDisableRequest request,
        HttpContext httpContext,
        ISender sender,
        IOptions<AuthOptions> authOptions,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(httpContext.User.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out var userId)
            || userId == Guid.Empty)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.InvalidCredentials);
            return Results.Empty;
        }

        var result = await sender.Send(
            new DeleteMyAccountCommand(
                userId,
                request.Password ?? string.Empty,
                request.Code,
                httpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(
                httpContext,
                result.Error,
                result.Error == AuthErrors.RateLimitExceeded
                    ? TenancyProblemWriter.RetryAfterFrom(
                        authOptions.Value, authOptions.Value.RateLimitDeleteAccountWindowMinutes)
                    : null);

            return Results.Empty;
        }

        AuthEndpoints.DeleteRefreshCookie(httpContext);
        return Results.NoContent();
    }

    // ---------- helpers ----------

    private static bool TryGetTenantAndActor(ClaimsPrincipal principal, out Guid tenantId, out Guid actorId)
    {
        tenantId = Guid.Empty;
        actorId = Guid.Empty;

        if (principal.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (!Guid.TryParse(principal.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out actorId)
            || actorId == Guid.Empty)
        {
            return false;
        }

        return Guid.TryParse(principal.FindFirst(AuthEndpoints.TenantIdClaim)?.Value, out tenantId)
            && tenantId != Guid.Empty;
    }

    /// <summary>
    /// <c>page</c>/<c>pageSize</c>: defecto 1/20; <c>pageSize</c> mayor que 100 se CLAMPEA (F-06);
    /// no numéricos o &lt; 1 ⇒ <c>400 ValidationFailed</c> (el handler de excepciones escribe el
    /// ProblemDetails con el diccionario <c>errors</c>).
    /// </summary>
    private static bool TryParsePagination(HttpContext httpContext, out int page, out int pageSize)
    {
        page = 1;
        pageSize = DefaultPageSize;

        var rawPage = httpContext.Request.Query["page"].FirstOrDefault();
        var rawPageSize = httpContext.Request.Query["pageSize"].FirstOrDefault();

        if (rawPage is not null
            && (!int.TryParse(rawPage, CultureInfo.InvariantCulture, out page) || page < 1))
        {
            return ThrowValidationFailure(httpContext, "Page", "Page must be a positive integer");
        }

        if (rawPageSize is not null)
        {
            if (!int.TryParse(rawPageSize, CultureInfo.InvariantCulture, out pageSize))
            {
                return ThrowValidationFailure(httpContext, "PageSize", "PageSize must be a positive integer");
            }

            if (pageSize < 1)
            {
                return ThrowValidationFailure(httpContext, "PageSize", "PageSize must be at least 1");
            }

            if (pageSize > MaxPageSize)
            {
                pageSize = MaxPageSize; // F-06: clamp, no rechazo
            }
        }

        return true;
    }

    private static bool ThrowValidationFailure(HttpContext httpContext, string field, string message)
    {
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        throw new ValidationFailedException([new ValidationError(field, message)]);
    }
}
