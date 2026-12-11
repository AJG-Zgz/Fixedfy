using System.Text.Json;
using System.Text.Json.Nodes;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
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
    IDateTimeProvider clock) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Límite de la columna <c>AuditLogs.Diff</c> (migración <c>AddIdentitySchema</c>).</summary>
    public const int MaxDiffLength = 2048;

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

        await auditLogger.LogAsync(
            new AuditLogEntry(
                description.TenantId,
                description.ActorId,
                description.Action,
                description.Entity,
                description.EntityId,
                description.Diff,
                clock.UtcNow),
            cancellationToken);

        return response;
    }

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
                    var action = success
                        ? "LoginSuccess"
                        : result?.Error.Code == AuthErrors.AccountLocked.Code ? "AccountLocked" : "LoginFailed";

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

                    return new AuditDescription(action, tenantId, actorId, "User", entityId, diff);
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
                        diff);
                }

            case LogoutCommand logout:
                return new AuditDescription(
                    "Logout",
                    logout.TenantId,
                    logout.UserId,
                    "User",
                    logout.UserId?.ToString(),
                    Truncate(Serialize(new { ip = logout.IpAddress, allDevices = logout.AllDevices }), MaxDiffLength));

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
                        diff);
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
                        diff);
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
                        diff);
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

                    return new AuditDescription(action, tenantId, actorId, "Membership", entityId, diff);
                }

            default:
                return default;
        }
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

    private readonly record struct AuditDescription(
        string? Action,
        Guid? TenantId,
        Guid? ActorId,
        string Entity,
        string? EntityId,
        string? Diff);
}
