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
/// metadatos (IP, user-agent, motivo): nunca email, contraseña ni tokens.
/// </summary>
public sealed class AuditingBehavior<TRequest, TResponse>(
    IAuditLogger auditLogger,
    IDateTimeProvider clock) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var response = await next();

        var description = Describe(request, response);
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

    private static AuditDescription Describe(TRequest request, TResponse response)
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

                var diff = Serialize(new
                {
                    ip = login.IpAddress,
                    userAgent = login.UserAgent,
                    failureReason = success ? null : result?.Error.Code,
                });

                return new AuditDescription(
                    action,
                    success ? result!.Value.TenantId : null,
                    success ? result!.Value.UserId : null,
                    success ? result!.Value.UserId.ToString() : null,
                    diff);
            }

            case RefreshCommand refresh:
            {
                var result = response as Result<AuthTokens>;
                var success = result is { IsSuccess: true };
                var action = success
                    ? "TokenRefreshed"
                    : result?.Error.Code == AuthErrors.TokenReused.Code ? "TokenReused" : "TokenRefreshFailed";

                var diff = Serialize(new
                {
                    ip = refresh.IpAddress,
                    userAgent = refresh.UserAgent,
                    failureReason = success ? null : result?.Error.Code,
                });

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
                    Serialize(new { ip = logout.IpAddress, allDevices = logout.AllDevices }));

            default:
                return default;
        }
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value);

    private readonly record struct AuditDescription(
        string? Action,
        Guid? TenantId,
        Guid? ActorId,
        string? EntityId,
        string? Diff);
}
