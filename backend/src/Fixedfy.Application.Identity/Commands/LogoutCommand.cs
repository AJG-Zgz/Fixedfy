using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using MediatR;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Logout individual (token actual) o global (<paramref name="AllDevices"/>).
/// El <paramref name="UserId"/> viene SIEMPRE del access token validado, no del cuerpo.
/// </summary>
public sealed record LogoutCommand(
    string? RefreshToken,
    bool AllDevices,
    Guid? UserId,
    Guid? TenantId,
    string? IpAddress = null) : ICommand<Result>;

public sealed class LogoutCommandHandler(
    IRefreshTokenStore refreshTokens,
    IDateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<LogoutCommand, Result>
{
    /// <summary>
    /// SEC-RES-001: intento inicial + 2 reintentos acotados para el logout global en carrera
    /// contra una rotación de refresh.
    /// </summary>
    private const int MaxAllDevicesAttempts = 3;

    public async Task<Result> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;

        if (request.AllDevices)
        {
            if (request.UserId is not { } userId || userId == Guid.Empty)
            {
                return Result.Success();
            }

            await RevokeAllDevicesAsync(UserId.From(userId), cancellationToken);

            await publisher.Publish(
                new UserLoggedOut(UserId.From(userId), request.TenantId ?? Guid.Empty, AllDevices: true, now),
                cancellationToken);

            return Result.Success();
        }

        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Result.Success();
        }

        var hash = RefreshTokenSecret.Hash(request.RefreshToken);
        var token = await refreshTokens.FindByHashAsync(hash, cancellationToken);

        if (token is null)
        {
            return Result.Success();
        }

        token.Revoke("UserLoggedOut", clock);

        if (await SaveSingleAsync(hash, cancellationToken))
        {
            await publisher.Publish(
                new UserLoggedOut(token.UserId, token.TenantId, AllDevices: false, now),
                cancellationToken);
        }

        return Result.Success();
    }

    /// <summary>
    /// SEC-RES-001 (re-auditoría OWASP): en la carrera logout ↔ refresh el logout puede perder la
    /// escritura condicional (revocación por <c>RefreshToken.Version</c>, CO-004) y el guardado
    /// lanza <see cref="RefreshTokenConcurrencyException"/>. Sin captura, el logout terminaba en
    /// 500 aunque la carrera ya hubiera consumido el token.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Relectura tras la pérdida: si el token ya está revocado (la rotación ganó) o ya no existe,
    /// el logout es IDEMPOTENTE: éxito sin 500 y SIN publicar <see cref="UserLoggedOut"/> (el
    /// usuario acabó con una sesión nueva, no sin sesión).
    /// </para>
    /// <para>
    /// Si el token sigue activo tras la pérdida (caso raro), se reintenta revocar + guardar UNA
    /// vez sobre la entidad recién leída; nunca se toca el token NUEVO creado por la rotación.
    /// Si el reintento vuelve a perderse y el token ya no está activo, se reporta éxito; si el
    /// conflicto persiste con el token aún activo, se relanza la excepción: no se reporta éxito
    /// dejando vivo un token que el usuario pidió revocar.
    /// </para>
    /// </remarks>
    /// <returns>
    /// <c>true</c> si ESTA petición completó la revocación (publicar <see cref="UserLoggedOut"/>);
    /// <c>false</c> si el token ya fue consumido en la carrera (logout idempotente, sin evento).
    /// </returns>
    private async Task<bool> SaveSingleAsync(string tokenHash, CancellationToken cancellationToken)
    {
        try
        {
            await refreshTokens.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (RefreshTokenConcurrencyException)
        {
            var raced = await refreshTokens.FindByHashAsync(tokenHash, cancellationToken);
            if (raced is null || raced.IsRevoked)
            {
                return false; // logout idempotente: ya consumido en la carrera, sin evento.
            }

            raced.Revoke("UserLoggedOut", clock);
            try
            {
                await refreshTokens.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (RefreshTokenConcurrencyException)
            {
                var lastChance = await refreshTokens.FindByHashAsync(tokenHash, cancellationToken);
                if (lastChance is not null && !lastChance.IsRevoked)
                {
                    throw; // conflicto persistente con el token aún activo: fallo explícito.
                }

                return false;
            }
        }
    }

    /// <summary>
    /// SEC-RES-001 / TOCTOU-1 (8.12): el logout global también pierde carreras contra la rotación
    /// (CO-004). Se reintenta acotado (≤<see cref="MaxAllDevicesAttempts"/> intentos): cada
    /// <see cref="IRefreshTokenStore.RevokeAllForUserAsync"/> re-lee los tokens aún activos y
    /// revoca solo esos, de modo que el token NUEVO creado por la rotación ganadora acaba
    /// revocado también.
    /// </summary>
    /// <remarks>
    /// <para>
    /// TOCTOU-1: un save exitoso NO basta como condición de salida. El INSERT del hijo de la
    /// rotación puede CONFIRMARSE después del último save del logout-all (la revocación ya no lo
    /// vio: no existía al leer). Por eso la condición de salida real es "cero tokens activos",
    /// verificada POST-guardado con <see cref="IRefreshTokenStore.GetActiveByUserAsync"/>: si la
    /// re-lectura encuentra activos (hijo insertado tardíamente), el siguiente intento los revoca
    /// y guarda, dentro del mismo límite de intentos.
    /// </para>
    /// <para>
    /// Si tras agotar el límite siguen existiendo activos (o el conflicto persiste con tokens
    /// vivos), se PROPAGA la excepción: un logout-all que reporte éxito NUNCA deja tokens activos
    /// sin revocar (fallo explícito, no un 204 con sesiones residuales).
    /// </para>
    /// </remarks>
    private async Task RevokeAllDevicesAsync(UserId userId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= MaxAllDevicesAttempts; attempt++)
        {
            await refreshTokens.RevokeAllForUserAsync(userId, "LogoutAllDevices", cancellationToken);
            try
            {
                await refreshTokens.SaveChangesAsync(cancellationToken);
            }
            catch (RefreshTokenConcurrencyException) when (attempt < MaxAllDevicesAttempts)
            {
                // Reintento con re-lectura fresca en RevokeAllForUserAsync.
                continue;
            }

            // TOCTOU-1: verificación post-guardado — la garantía real es "0 tokens activos".
            var activeAfterSave = await refreshTokens.GetActiveByUserAsync(userId, cancellationToken);
            if (activeAfterSave.Count == 0)
            {
                return;
            }

            if (attempt == MaxAllDevicesAttempts)
            {
                // Límite agotado con tokens activos residuales: fallo explícito, nunca un 204
                // que reporte éxito dejando sesiones vivas.
                throw new RefreshTokenConcurrencyException(
                    new InvalidOperationException(
                        $"Logout-all agotó {MaxAllDevicesAttempts} intentos y persisten {activeAfterSave.Count} refresh tokens activos del usuario."));
            }

            // Quedan activos y hay intentos disponibles: el siguiente ciclo los revoca y guarda.
        }
    }
}
