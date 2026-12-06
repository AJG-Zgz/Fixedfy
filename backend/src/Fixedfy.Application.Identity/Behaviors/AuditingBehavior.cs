using System.Text.Json;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using MediatR;

namespace Fixedfy.Application.Identity.Behaviors;

/// <summary>
/// Auditoría transversal del pipeline MediatR para comandos de autenticación (spec 002,
/// requirement «Auditoría de eventos de autenticación»). El <c>diff</c> contiene únicamente
/// metadatos (IP, user-agent, motivo): nunca email, contraseña ni tokens. Tarea 8.5 (CO-011):
/// el diff se trunca a 2048 en origen (límite de la columna <c>AuditLogs.Diff</c>). Tarea S02:
/// en login fallido con usuario EXISTENTE, el audit lleva actor/tenant; email inexistente ⇒ null.
/// </summary>
public sealed class AuditingBehavior<TRequest, TResponse>(
    IAuditLogger auditLogger,
    IUserRepository users,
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
                "User",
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

                    // S02: en login fallido, actor/tenant salen del usuario REAL si el email existe;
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

                        tenantId = user?.TenantId;
                        actorId = user?.Id.Value;
                        entityId = user?.Id.Value.ToString();
                    }

                    return new AuditDescription(action, tenantId, actorId, entityId, diff);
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
                        success ? result!.Value.UserId.ToString() : null,
                        diff);
                }

            case LogoutCommand logout:
                return new AuditDescription(
                    "Logout",
                    logout.TenantId,
                    logout.UserId,
                    logout.UserId?.ToString(),
                    Truncate(Serialize(new { ip = logout.IpAddress, allDevices = logout.AllDevices }), MaxDiffLength));

            default:
                return default;
        }
    }

    /// <summary>CO-011: ningún diff persistido supera el límite de la columna, pase lo que pase.</summary>
    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    private static string Serialize(object value) => JsonSerializer.Serialize(value);

    private readonly record struct AuditDescription(
        string? Action,
        Guid? TenantId,
        Guid? ActorId,
        string? EntityId,
        string? Diff);
}
