using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.Events;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>Rotación de refresh token (spec 002, requirement «Refresh token rotativo»).</summary>
public sealed record RefreshCommand(
    string RefreshToken,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<AuthTokens>>;

public sealed class RefreshCommandValidator : AbstractValidator<RefreshCommand>
{
    public RefreshCommandValidator()
    {
        // Sin regla de presencia: un refresh token ausente NO es un fallo de forma, es un resultado
        // de autenticación (AuthErrors.MissingRefreshToken → 401) y el handler lo resuelve antes de
        // tocar el almacén. Si se validara aquí, el endpoint devolvería 400 y rompería el contrato
        // del escenario «Refresh sin cookie» (spec 002, tarea 3.1).
    }
}

public sealed class RefreshCommandHandler(
    IRefreshTokenStore refreshTokens,
    IJwtTokenGenerator jwtTokenGenerator,
    IUserRepository users,
    IMembershipResolver membershipResolver,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options) : IRequestHandler<RefreshCommand, Result<AuthTokens>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<AuthTokens>> Handle(RefreshCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Result.Failure<AuthTokens>(AuthErrors.MissingRefreshToken);
        }

        var now = clock.UtcNow;
        var tokenHash = RefreshTokenSecret.Hash(request.RefreshToken);
        var current = await refreshTokens.FindByHashAsync(tokenHash, cancellationToken);

        if (current is null)
        {
            return Result.Failure<AuthTokens>(AuthErrors.InvalidRefreshToken);
        }

        // Reuso: un token ya revocado/rotado que vuelve a presentarse ⇒ revocación en cascada.
        if (current.IsRevoked)
        {
            await refreshTokens.RevokeAllForUserAsync(current.UserId, "TokenReused", cancellationToken);

            // CO-004: si la cascada pierde una carrera (otra petición revoca a la vez), el
            // resultado para esta petición sigue siendo TokenReused: nunca un 500 de concurrencia.
            if (!await TrySaveChangesAsync(cancellationToken))
            {
                return Result.Failure<AuthTokens>(AuthErrors.TokenReused);
            }

            await publisher.Publish(
                new TokenReused(current.UserId, current.TenantId, request.IpAddress ?? "unknown", now),
                cancellationToken);

            return Result.Failure<AuthTokens>(AuthErrors.TokenReused);
        }

        if (current.IsExpired(clock))
        {
            return Result.Failure<AuthTokens>(AuthErrors.RefreshExpired);
        }

        var user = await users.GetByIdAsync(current.UserId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            return Result.Failure<AuthTokens>(AuthErrors.InvalidRefreshToken);
        }

        // Spec 003 (design §3.4): el refresh REVALIDA la membership en cada uso (ruta de plataforma
        // H1): una membership desactivada/eliminada corta la renovación con 403 NoActiveMembership,
        // incluso con el token aún válido (US-4/US-5: la desactivación surte efecto inmediato).
        // NUNCA hay fallback a User.TenantId (F-02). El tenant de la nueva cadena (token hijo,
        // access token y evento) sale de la membership resuelta (H7); el tenant del token padre se
        // conserva solo como dato del token en el evento TokenReused.
        var membership = await membershipResolver.ResolveAsync(current.UserId, cancellationToken);
        if (membership is null || membership.OrganizationId == Guid.Empty)
        {
            return Result.Failure<AuthTokens>(AuthErrors.NoActiveMembership);
        }

        var tenantId = membership.OrganizationId;

        current.Revoke("Rotated", clock);

        // CO-004 (triage 8.2) — rotación ATÓMICA (change `identity-refresh-atomic-rotation`,
        // aprobación humana 2026-12-07): el punto de SERIALIZACIÓN de la carrera es el UPDATE
        // condicional sobre la fila del token (`RefreshToken.Version`), que sigue siendo la
        // PRIMERA escritura de cada transacción; la INSERT del hijo no crea ciclo de locks.
        // Revocación del padre e INSERT del hijo viajan en un ÚNICO commit (transacción
        // implícita de SaveChanges), así que la visibilidad del hijo coincide con la de la
        // revocación: la ventana R-1/TOCTOU-1 (un hijo confirmado tras el último guardado del
        // logout-all) queda cerrada POR CONSTRUCCIÓN. El justificado del lote solo-UPDATE
        // anterior está rebatido en la propuesta del change. Si el commit pierde (concurrencia
        // o víctima de deadlock traducida por el almacén), el perdedor obtiene `TokenReused`
        // y ni siquiera confirma su INSERT: exactamente un ganador por carrera. El almacén además
        // desacopla TODAS las escrituras pendientes del change tracker al perder (UPDATE fallido
        // e hijo), de modo que el guardado de auditoría del pipeline (mismo DbContext) no pueda
        // confirmar el hijo del perdedor a posteriori.
        var newSecret = RefreshTokenSecret.Create();
        var next = RefreshToken.Create(
            current.UserId,
            tenantId,
            RefreshTokenSecret.Hash(newSecret),
            previousTokenHash: current.TokenHash,
            expiresAt: now.AddDays(_options.RefreshTokenDays),
            clock,
            request.IpAddress,
            request.UserAgent);

        await refreshTokens.AddAsync(next, cancellationToken);
        if (!await TrySaveChangesAsync(cancellationToken))
        {
            return Result.Failure<AuthTokens>(AuthErrors.TokenReused);
        }

        // H8: slug resuelto de la membership revalidada en BD en la emisión (sin lookup por petición).
        var accessToken = jwtTokenGenerator.GenerateAccessToken(
            current.UserId, tenantId, membership.OrganizationSlug, now);

        await publisher.Publish(
            new TokenRefreshed(current.UserId, tenantId, request.IpAddress ?? "unknown", now),
            cancellationToken);

        return Result.Success(new AuthTokens(
            current.UserId,
            tenantId,
            accessToken.Token,
            accessToken.ExpiresAt,
            newSecret,
            next.ExpiresAt,
            membership.PasswordChangeRequired));
    }

    /// <summary>
    /// CO-004: guarda traduciendo la pérdida de la carrera a <see langword="false"/>
    /// (el llamante devuelve <c>TokenReused</c>). Application no conoce EF; el almacén ya tradujo
    /// <c>DbUpdateConcurrencyException</c> y la condición de víctima de deadlock (SQL Server 1205
    /// / Postgres 40P01) a <see cref="RefreshTokenConcurrencyException"/>. La excepción del puerto
    /// significa "carrera perdida o víctima de deadlock": nunca se propaga como 500.
    /// </summary>
    private async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await refreshTokens.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (RefreshTokenConcurrencyException)
        {
            return false;
        }
    }
}
