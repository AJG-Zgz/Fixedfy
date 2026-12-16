using System.Text.Json;
using System.Text.Json.Nodes;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using MediatR;

namespace Fixedfy.Application.Identity.Behaviors;

/// <summary>
/// Auditoría transversal del pipeline MediatR para comandos de autenticación (spec 002,
/// requirement «Auditoría de eventos de autenticación») y de tenancy (spec 003, US-8). El
/// <c>diff</c> contiene únicamente metadatos (IP, user-agent, rol/estado anterior→nuevo, motivo):
/// nunca email, contraseña ni tokens (H14). Tarea 8.5 (CO-011): el diff se trunca a 2048 en origen
/// (límite de la columna <c>AuditLogs.Diff</c>). Tarea S02: en login fallido con usuario
/// EXISTENTE, el audit lleva actor/tenant; email inexistente ⇒ null. H7 (spec 003): el tenant del
/// audit sale de la MEMBERSHIP resuelta, nunca de <c>User.TenantId</c> (F-02).
/// <para>
/// <b>Spec 004</b>: acciones nuevas de 2FA/privacidad
/// (<c>TwoFactorSetup</c>, <c>TwoFactorActivated</c>, <c>TwoFactorDisabled</c>,
/// <c>TwoFactorLoginSuccess</c>, <c>TwoFactorChallengeIssued</c> — login con challenge pendiente,
/// NUNCA <c>LoginFailed</c> —, <c>TwoFactorFailed</c>, <c>RecoveryCodesRegenerated</c>,
/// <c>AccountExported</c>, <c>AccountDeleted</c>); el tick de retención NO audita por este
/// pipeline (H-14: su auditoría por usuario la escribe directamente el handler con IAuditLogger).
/// Los diff de 2FA jamás incluyen el secreto, la URI otpauth, códigos de recuperación ni el token
/// de challenge (H14; solo ip/ua/failureReason). S-02: las columnas
/// <c>AuditLogs.IpAddress/UserAgent</c> se capturan del comando (o del puerto
/// <see cref="IIpContext"/> como replego; entradas de sistema quedan NULL).
/// </para>
/// </summary>
/// <remarks>
/// Los comandos de tenancy auditan SUCCESO con las acciones canónicas de US-8
/// (<c>OrganizationProvisioned</c>, <c>MemberInvited</c>, <c>MemberActivated</c>,
/// <c>MemberDeactivated</c>, <c>MemberRoleChanged</c>, <c>FirstPasswordChanged</c>) y los fallos
/// con el sufijo <c>Failed</c> + <c>failureReason</c> en el diff (patrón de 002
/// <c>LoginFailed</c>/<c>TokenRefreshFailed</c>): los intentos denegados (p. ej. un Agent contra
/// <c>User:Invite</c>) quedan registrados con valor forense, sin mezclarse con las mutaciones.
/// </remarks>
public sealed class AuditingBehavior<TRequest, TResponse>(
    IAuditLogger auditLogger,
    IUserRepository users,
    IMembershipResolver membershipResolver,
    IDateTimeProvider clock,
    IIpContext? ipContext = null) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Límite de la columna <c>AuditLogs.Diff</c> (migración <c>AddIdentitySchema</c>).</summary>
    public const int MaxDiffLength = 2048;

    /// <summary>Límite de la columna <c>AuditLogs.IpAddress</c> (S-02, DB-01).</summary>
    private const int MaxIpAddressLength = 64;

    /// <summary>Límite de la columna <c>AuditLogs.UserAgent</c> (S-02, DB-01).</summary>
    private const int MaxUserAgentLength = 512;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var response = await next();

        var description = await DescribeAsync(request, response, cancellationToken);
        if (description.Action is null)
        {
            return response;
        }

        // S-02: prioridad del valor del comando (patrón 002/003); replego al puerto de la
        // petición cuando el comando no lo trae; comandos de sistema quedan NULL.
        var ipAddress = ClipColumnValue(description.IpAddress ?? ipContext?.Snapshot.IpAddress, MaxIpAddressLength);
        var userAgent = ClipColumnValue(description.UserAgent ?? ipContext?.Snapshot.UserAgent, MaxUserAgentLength);

        await auditLogger.LogAsync(
            new AuditLogEntry(
                description.TenantId,
                description.ActorId,
                description.Action,
                description.Entity,
                description.EntityId,
                description.Diff,
                clock.UtcNow,
                ipAddress,
                userAgent),
            cancellationToken);

        return response;
    }

    private static string? ClipColumnValue(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    private async Task<AuditDescription> DescribeAsync(
        TRequest request,
        TResponse response,
        CancellationToken cancellationToken)
    {
        switch (request)
        {
            case LoginCommand login:
                {
                    var result = response as Result<AuthTokens>;
                    var success = result is { IsSuccess: true };

                    // H-05 (spec 004): éxito con challenge pendiente = TwoFactorChallengeIssued,
                    // NUNCA LoginFailed ni LoginSuccess (el login aún no terminó y no falló).
                    var action = success
                        ? result!.Value.TwoFactorRequired ? "TwoFactorChallengeIssued" : "LoginSuccess"
                        : result?.Error.Code == AuthErrors.AccountLocked.Code ? "AccountLocked" : "LoginFailed";

                    // El diff JAMÁS incluye el token de challenge (H14): solo ip/ua/motivo.
                    var diff = Truncate(Serialize(new
                    {
                        ip = login.IpAddress,
                        userAgent = login.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    // S02 + H7: en login fallido, actor/tenant salen del usuario REAL si el email
                    // existe y de su MEMBERSHIP resuelta en BD (nunca de User.TenantId, F-02);
                    // para un email inexistente quedan null (no se filtra la existencia de cuentas).
                    Guid? tenantId;
                    Guid? actorId;
                    string? entityId;
                    if (success)
                    {
                        tenantId = result!.Value.TenantId;
                        actorId = result.Value.UserId;
                        entityId = result.Value.UserId.ToString();
                    }
                    else
                    {
                        var user = await users.FindByEmailAsync(
                            login.Email.Trim().ToLowerInvariant(),
                            cancellationToken);

                        var membership = user is null
                            ? null
                            : await membershipResolver.ResolveAsync(user.Id, cancellationToken);

                        tenantId = membership?.OrganizationId;
                        actorId = user?.Id.Value;
                        entityId = user?.Id.Value.ToString();
                    }

                    return new AuditDescription(
                        action, tenantId, actorId, "User", entityId, diff, login.IpAddress, login.UserAgent);
                }

            case RefreshCommand refresh:
                {
                    var result = response as Result<AuthTokens>;
                    var success = result is { IsSuccess: true };
                    var action = success
                        ? "TokenRefreshed"
                        : result?.Error.Code == AuthErrors.TokenReused.Code ? "TokenReused" : "TokenRefreshFailed";

                    var diff = Truncate(Serialize(new
                    {
                        ip = refresh.IpAddress,
                        userAgent = refresh.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    return new AuditDescription(
                        action,
                        success ? result!.Value.TenantId : null,
                        success ? result!.Value.UserId : null,
                        "User",
                        success ? result!.Value.UserId.ToString() : null,
                        diff,
                        refresh.IpAddress,
                        refresh.UserAgent);
                }

            case LogoutCommand logout:
                return new AuditDescription(
                    "Logout",
                    logout.TenantId,
                    logout.UserId,
                    "User",
                    logout.UserId?.ToString(),
                    Truncate(Serialize(new { ip = logout.IpAddress, allDevices = logout.AllDevices }), MaxDiffLength),
                    logout.IpAddress,
                    UserAgent: null);

            case ProvisionOrganizationCommand provision:
                {
                    var result = response as Result<ProvisionedOrganization>;
                    var success = result is { IsSuccess: true };
                    var action = success ? "OrganizationProvisioned" : "OrganizationProvisionedFailed";

                    var diff = Truncate(Serialize(new
                    {
                        ip = provision.IpAddress,
                        userAgent = provision.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    return new AuditDescription(
                        action,
                        success ? result!.Value.OrganizationId : null,
                        success ? result!.Value.AdminUserId : null,
                        "Organization",
                        success ? result!.Value.OrganizationId.ToString() : null,
                        diff,
                        provision.IpAddress,
                        provision.UserAgent);
                }

            case InviteUserCommand invite:
                {
                    var result = response as Result<InvitedUser>;
                    var success = result is { IsSuccess: true };
                    var action = success ? "MemberInvited" : "MemberInvitedFailed";

                    var diff = Truncate(Serialize(new
                    {
                        ip = invite.IpAddress,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    return new AuditDescription(
                        action,
                        invite.TenantId,
                        invite.ActorId,
                        "Membership",
                        success ? result!.Value.UserId.ToString() : null,
                        diff,
                        invite.IpAddress,
                        UserAgent: null);
                }

            case ManageUserCommand manage:
                {
                    var result = response as Result<ManagedUser>;
                    var success = result is { IsSuccess: true };
                    var value = result?.Value;

                    // Una entrada con la COMBINACIÓN (H11): la acción refleja la transición
                    // efectiva de estado; si solo cambió el rol, MemberRoleChanged. Un no-op
                    // exitoso (valores ya vigentes, idempotente) se registra como MemberManaged.
                    string action;
                    if (!success)
                    {
                        action = "MemberManageFailed";
                    }
                    else if (value!.PreviousStatus is not null && value.PreviousStatus != value.Status)
                    {
                        action = value.Status == "Active" ? "MemberActivated" : "MemberDeactivated";
                    }
                    else if (value.PreviousRole is not null && value.PreviousRole != value.Role)
                    {
                        action = "MemberRoleChanged";
                    }
                    else
                    {
                        action = "MemberManaged";
                    }

                    var diff = Truncate(Serialize(new
                    {
                        ip = manage.IpAddress,
                        previousRole = value?.PreviousRole,
                        newRole = value?.Role,
                        previousStatus = value?.PreviousStatus,
                        newStatus = value?.Status,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    return new AuditDescription(
                        action,
                        manage.TenantId,
                        manage.ActorId,
                        "Membership",
                        success ? value!.UserId.ToString() : manage.TargetUserId.ToString(),
                        diff,
                        manage.IpAddress,
                        UserAgent: null);
                }

            case ChangeOwnPasswordCommand changePassword:
                {
                    var result = response as Result<PasswordChanged>;
                    var success = result is { IsSuccess: true };
                    var action = success ? "FirstPasswordChanged" : "FirstPasswordChangeFailed";

                    var diff = Truncate(Serialize(new
                    {
                        ip = changePassword.IpAddress,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    // En fallo (p. ej. contraseña actual incorrecta, 401) el tenant/actor salen
                    // de la membership del usuario real (S02 análogo; sin revelar nada al diff).
                    Guid? tenantId;
                    Guid? actorId;
                    string? entityId;
                    if (success)
                    {
                        tenantId = result!.Value.TenantId;
                        actorId = result.Value.UserId;
                        entityId = result.Value.MembershipId.ToString();
                    }
                    else
                    {
                        var membership = await membershipResolver.ResolveAsync(
                            Domain.Identity.ValueObjects.UserId.From(changePassword.UserId),
                            cancellationToken);

                        tenantId = membership?.OrganizationId;
                        actorId = changePassword.UserId == Guid.Empty ? null : changePassword.UserId;
                        entityId = actorId?.ToString();
                    }

                    return new AuditDescription(action, tenantId, actorId, "Membership", entityId, diff,
                        changePassword.IpAddress, UserAgent: null);
                }

            // ------------------------------------------------------------------ Spec 004: 2FA/privacidad

            case BeginTwoFactorSetupCommand setup:
                {
                    var result = response as Result<TwoFactorSetupStarted>;
                    var success = result is { IsSuccess: true };

                    // El diff JAMÁS incluye el secreto ni la URI otpauth (H14): solo metadatos.
                    var diff = Truncate(Serialize(new
                    {
                        ip = setup.IpAddress,
                        userAgent = setup.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    var (tenantId, actorId) = await ResolveSelfServiceContextAsync(
                        setup.ActorId, result?.Error, cancellationToken);

                    return new AuditDescription(
                        success ? "TwoFactorSetup" : "TwoFactorSetupFailed",
                        tenantId, actorId, "User", setup.ActorId.ToString(), diff,
                        setup.IpAddress, setup.UserAgent);
                }

            case ActivateTwoFactorCommand activate:
                {
                    var result = response as Result<RecoveryCodesIssued>;
                    var success = result is { IsSuccess: true };

                    // Jamás códigos de recuperación en el diff (H14).
                    var diff = Truncate(Serialize(new
                    {
                        ip = activate.IpAddress,
                        userAgent = activate.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    var (tenantId, actorId) = await ResolveSelfServiceContextAsync(
                        activate.ActorId, result?.Error, cancellationToken);

                    return new AuditDescription(
                        success ? "TwoFactorActivated" : "TwoFactorActivatedFailed",
                        tenantId, actorId, "User", activate.ActorId.ToString(), diff,
                        activate.IpAddress, activate.UserAgent);
                }

            case RegenerateRecoveryCodesCommand regenerate:
                {
                    var result = response as Result<RecoveryCodesIssued>;
                    var success = result is { IsSuccess: true };

                    var diff = Truncate(Serialize(new
                    {
                        ip = regenerate.IpAddress,
                        userAgent = regenerate.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    var (tenantId, actorId) = await ResolveSelfServiceContextAsync(
                        regenerate.ActorId, result?.Error, cancellationToken);

                    return new AuditDescription(
                        success ? "RecoveryCodesRegenerated" : "RecoveryCodesRegeneratedFailed",
                        tenantId, actorId, "User", regenerate.ActorId.ToString(), diff,
                        regenerate.IpAddress, regenerate.UserAgent);
                }

            case DisableTwoFactorCommand disable:
                {
                    var result = response as Result<TwoFactorDeactivated>;
                    var success = result is { IsSuccess: true };

                    // TwoFactorMandatory (409, H-11) también audita como fallo (valor forense).
                    var diff = Truncate(Serialize(new
                    {
                        ip = disable.IpAddress,
                        userAgent = disable.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    var (tenantId, actorId) = await ResolveSelfServiceContextAsync(
                        disable.ActorId, result?.Error, cancellationToken);

                    return new AuditDescription(
                        success ? "TwoFactorDisabled" : "TwoFactorDisabledFailed",
                        tenantId, actorId, "User", disable.ActorId.ToString(), diff,
                        disable.IpAddress, disable.UserAgent);
                }

            case VerifyTwoFactorCommand verify:
                {
                    var result = response as Result<AuthTokens>;
                    var success = result is { IsSuccess: true };

                    // Éxito = sesión emitida (TwoFactorLoginSuccess); cualquier fallo = TwoFactorFailed
                    // (incluye token inválido y TwoFactorLocked).
                    var action = success ? "TwoFactorLoginSuccess" : "TwoFactorFailed";

                    // El diff JAMÁS incluye el token ni el código (H14): solo ip/ua/motivo.
                    var diff = Truncate(Serialize(new
                    {
                        ip = verify.IpAddress,
                        userAgent = verify.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    Guid? tenantId;
                    Guid? actorId;
                    string? entityId;
                    if (success)
                    {
                        tenantId = result!.Value.TenantId;
                        actorId = result.Value.UserId;
                        entityId = result.Value.UserId.ToString();
                    }
                    else
                    {
                        // El comando no lleva usuario: el challenge lo identifica por hash
                        // (challenge válido pero código erróneo ⇒ actor conocido; token inválido
                        // ⇒ null, sin filtrar existencias).
                        var challengeUser = await users.FindByChallengeTokenHashAsync(
                            ChallengeTokenHasher.Hash(verify.TwoFactorToken), cancellationToken);
                        var membership = challengeUser is null
                            ? null
                            : await membershipResolver.ResolveAsync(challengeUser.Id, cancellationToken);

                        tenantId = membership?.OrganizationId;
                        actorId = challengeUser?.Id.Value;
                        entityId = challengeUser?.Id.Value.ToString();
                    }

                    return new AuditDescription(
                        action, tenantId, actorId, "User", entityId, diff,
                        verify.IpAddress, verify.UserAgent);
                }

            case ExportMyDataCommand export:
                {
                    var result = response as Result<PersonalDataExport>;
                    var success = result is { IsSuccess: true };

                    // El contenido del export JAMÁS va al diff (H14): solo metadatos.
                    var diff = Truncate(Serialize(new
                    {
                        ip = export.IpAddress,
                        userAgent = export.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    var (tenantId, actorId) = await ResolveSelfServiceContextAsync(
                        export.ActorId, result?.Error, cancellationToken);

                    return new AuditDescription(
                        success ? "AccountExported" : "AccountExportFailed",
                        tenantId, actorId, "User", export.ActorId.ToString(), diff,
                        export.IpAddress, export.UserAgent);
                }

            case DeleteMyAccountCommand delete:
                {
                    var result = response as Result<DeletedAccount>;
                    var success = result is { IsSuccess: true };

                    var diff = Truncate(Serialize(new
                    {
                        ip = delete.IpAddress,
                        userAgent = delete.UserAgent,
                        failureReason = success ? null : result?.Error.Code,
                    }), MaxDiffLength);

                    var (tenantId, actorId) = await ResolveSelfServiceContextAsync(
                        delete.ActorId, result?.Error, cancellationToken);

                    return new AuditDescription(
                        success ? "AccountDeleted" : "AccountDeleteFailed",
                        tenantId, actorId, "User", delete.ActorId.ToString(), diff,
                        delete.IpAddress, delete.UserAgent);
                }

            // H-14: el tick de retención NO audita por este pipeline (NoOp sin candidatos no
            // audita; por cada usuario anonimizado el handler escribe directamente
            // RetentionAnonymized con actor sistema).
            case RetentionAnonymizationTickCommand:
                return default;

            default:
                return default;
        }
    }

    /// <summary>
    /// Contexto actor/tenant de los comandos self-service de 004: el actor viene del comando
    /// (token); el tenant sale SIEMPRE de la membership resuelta en BD (H7/F-02). En fallo con
    /// <c>InvalidCredentials</c> sin membership (actor inexistente) el actor queda null: no se
    /// filtran existencias (patrón S02 del login de 002).
    /// </summary>
    private async Task<(Guid? TenantId, Guid? ActorId)> ResolveSelfServiceContextAsync(
        Guid actorId,
        Error? failureError,
        CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty)
        {
            return (null, null);
        }

        var membership = await membershipResolver.ResolveAsync(
            Domain.Identity.ValueObjects.UserId.From(actorId), cancellationToken);

        // Contratos self-service: un actor inexistente responde 401 InvalidCredentials — mismo
        // tratamiento que el login de 002 (actor/tenant null, sin revelar existencias).
        if (membership is null && failureError?.Code == AuthErrors.InvalidCredentials.Code)
        {
            return (null, null);
        }

        return (membership?.OrganizationId, actorId);
    }

    /// <summary>
    /// CO-011: ningún diff persistido supera el límite de la columna, pase lo que pase.
    /// S-3 (AUD-01): el recorte a ciegas del documento serializado podía dejar el diff NO
    /// parseable (corte dentro de un string o de un escape JSON) e incluso partir un par
    /// suplente. JSON-safe con cambio contenido: si el documento excede el límite se CAPAN los
    /// valores de texto (origen habitual del exceso: user-agent o campos forjados) y se
    /// re-serializa; si aún así excede, se persiste un marcador compacto. El valor persistido
    /// es SIEMPRE JSON válido y ≤ <paramref name="maxLength"/>. Los metadatos forenses
    /// esenciales (acción, actor, tenant, entidad) viajan en columnas propias del audit log y
    /// no se pierden.
    /// </summary>
    /// <summary>Marca compacta cuando ni el capado de valores deja el diff dentro del límite.</summary>
    private static readonly string TruncationMarker = Serialize(new { diffTruncated = true });

    /// <summary>Tope por valor de texto en el diff recortado (muy por debajo del límite de columna).</summary>
    private const int MaxDiffTextValueLength = 512;

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        try
        {
            var node = JsonNode.Parse(value);
            if (node is null)
            {
                return TruncationMarker;
            }

            CapTextValues(node, MaxDiffTextValueLength);

            var capped = node.ToJsonString();
            return capped.Length <= maxLength
                ? capped
                : TruncationMarker;
        }
        catch (JsonException)
        {
            // La entrada sale SIEMPRE de Serialize (documento JSON válido); ante cualquier
            // desviación se persiste el marcador válido, nunca un valor corrupto.
            return TruncationMarker;
        }
    }

    /// <summary>Capa RECURSIVAMENTE los valores de texto del documento a <paramref name="maxChars"/>.</summary>
    private static void CapTextValues(JsonNode node, int maxChars)
    {
        if (node is JsonObject @object)
        {
            foreach (var property in @object.ToArray())
            {
                if (property.Value is JsonValue value
                    && value.TryGetValue<string>(out var text)
                    && text.Length > maxChars)
                {
                    @object[property.Key] = CapText(text, maxChars);
                }
                else if (property.Value is not null)
                {
                    CapTextValues(property.Value, maxChars);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                var item = array[index];
                if (item is JsonValue value
                    && value.TryGetValue<string>(out var text)
                    && text.Length > maxChars)
                {
                    array[index] = CapText(text, maxChars);
                }
                else if (item is not null)
                {
                    CapTextValues(item, maxChars);
                }
            }
        }
    }

    /// <summary>Recorte que no parte un par suplente UTF-16 en el borde (JSON-safe).</summary>
    private static string CapText(string text, int maxChars)
    {
        if (char.IsHighSurrogate(text[maxChars - 1]))
        {
            maxChars--;
        }

        return text[..maxChars];
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value);

    /// <summary>Contexto de audit resuelto (con IP/UA para las columnas nuevas de S-02).</summary>
    private readonly record struct AuditDescription(
        string? Action,
        Guid? TenantId,
        Guid? ActorId,
        string Entity,
        string? EntityId,
        string? Diff,
        string? IpAddress = null,
        string? UserAgent = null);
}
