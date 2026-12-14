using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// US-6 (spec 004): compone el export RGPD del titular a partir de los puertos de lectura
/// (H-16): perfil del agregado <c>User</c>, resumen 2FA (sin secretos), memberships
/// (<see cref="IRetentionCandidateStore.GetMembershipStatesAsync"/> — lectura del propio titular),
/// metadatos de sesiones (<c>IRefreshTokenStore.GetSessionMetadataByUserAsync</c>) y trail de
/// auditoría propio ≤365 días con IP/UA (<see cref="IAuditLogReader"/>; históricos → null, S-02).
/// </summary>
/// <remarks>
/// La ventana del trail es EXACTAMENTE 365 días (US-6); el endpoint y la descarga los monta BE-04.
/// </remarks>
public sealed class ExportMyDataCommandHandler(
    IUserRepository users,
    IRateLimiter rateLimiter,
    IRefreshTokenStore refreshTokens,
    IDateTimeProvider clock,
    IOptions<AuthOptions> options,
    IRetentionCandidateStore? membershipStates = null,
    IAuditLogReader? auditLogReader = null) : IRequestHandler<ExportMyDataCommand, Result<PersonalDataExport>>
{
    /// <summary>Ventana del trail de auditoría propio (US-6: últimos 365 días).</summary>
    public static readonly TimeSpan AuditTrailWindow = TimeSpan.FromDays(365);

    private readonly AuthOptions _options = options.Value;

    public async Task<Result<PersonalDataExport>> Handle(
        ExportMyDataCommand request,
        CancellationToken cancellationToken)
    {
        var rateLimit = await RateLimitGate.EnforceAsync(rateLimiter,
            [new RateLimitPartition(RateLimitKeys.ExportUser(request.ActorId),
                _options.RateLimitExportMax,
                TimeSpan.FromMinutes(_options.RateLimitExportWindowMinutes))],
            cancellationToken);
        if (rateLimit is { } denied)
        {
            return Result.Failure<PersonalDataExport>(denied);
        }

        // Colecciones hidratadas: RemainingRecoveryCodes cuenta las hijas del agregado.
        var user = await users.GetByIdWithTwoFactorStateAsync(UserId.From(request.ActorId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<PersonalDataExport>(AuthErrors.InvalidCredentials);
        }

        var now = clock.UtcNow;

        // Datos del PROPIO titular (self-service): la lectura por UserId sin filtro de tenant es
        // la ruta autorizada del puerto (ver IRetentionCandidateStore).
        var memberships = await PortGuards.Required(membershipStates)
            .GetMembershipStatesAsync(user.Id.Value, cancellationToken);

        var sessions = await refreshTokens.GetSessionMetadataByUserAsync(user.Id, cancellationToken);

        var auditEntries = await PortGuards.Required(auditLogReader).GetByActorAsync(
            user.Id.Value,
            now.Subtract(AuditTrailWindow),
            now,
            cancellationToken);

        var export = new PersonalDataExport(
            new PersonalProfileEntry(
                user.Id.Value,
                user.Email.Value,
                user.CreatedAt,
                user.LastLoginAt,
                user.IsActive),
            new TwoFactorExportEntry(user.TwoFactorEnabled, user.RemainingRecoveryCodes),
            [.. memberships.Select(state => new MembershipExportEntry(
                state.OrganizationId,
                state.OrganizationName,
                state.Role,
                state.Status,
                state.CreatedAt,
                state.ActivatedAt,
                state.DeactivatedAt))],
            [.. sessions.Select(session => new SessionExportEntry(
                session.CreatedAt,
                session.ExpiresAt,
                session.RevokedAt))],
            [.. auditEntries]);

        return Result.Success(export);
    }
}
