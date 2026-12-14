using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// US-1, paso 1 «setup» (spec 004): genera el secreto Base32 (160 bits, puerto
/// <see cref="ITotpSecretGenerator"/> — BE-03), compone la URI <c>otpauth</c> con la lógica de
/// Application, lo CIFRA con <see cref="ISecretProtector"/> y lo guarda en estado «pendiente» vía
/// <c>User.BeginTwoFactorEnrollment</c>. El secreto y la URI se muestran UNA VEZ y jamás vuelven
/// al servidor (jamás en logs/auditoría/diff, H14; el QR lo dibuja el cliente con la URI).
/// </summary>
/// <remarks>
/// <para>Self-service: <paramref name="ActorId"/> SIEMPRE del token, nunca del cuerpo (plan §5).</para>
/// <para>
/// Gate de contraseña: con <c>PasswordChangeRequired=true</c> el gate de Api (D7) responde 403
/// ANTES de llegar aquí (precedencia); este comando NO duplica el gate.
/// </para>
/// <para>Rate-limit: 5/hora por usuario (AuthOptions; 429 + Retry-After en Api, H-15).</para>
/// </remarks>
public sealed record BeginTwoFactorSetupCommand(
    Guid ActorId,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<TwoFactorSetupStarted>>;

/// <summary>Respuesta de una sola vista: secreto Base32 en claro y URI otpauth (el cliente dibuja el QR).</summary>
public sealed record TwoFactorSetupStarted(string Secret, string OtpauthUri);

public sealed class BeginTwoFactorSetupCommandValidator : AbstractValidator<BeginTwoFactorSetupCommand>
{
    public BeginTwoFactorSetupCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
    }
}

public sealed class BeginTwoFactorSetupCommandHandler(
    IUserRepository users,
    IRateLimiter rateLimiter,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options,
    ITotpSecretGenerator? secretGenerator = null,
    ISecretProtector? secretProtector = null) : IRequestHandler<BeginTwoFactorSetupCommand, Result<TwoFactorSetupStarted>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<TwoFactorSetupStarted>> Handle(
        BeginTwoFactorSetupCommand request,
        CancellationToken cancellationToken)
    {
        // Fail-closed (5/h por usuario): la partición consume también los 409 (patrón de 003).
        var rateLimit = await RateLimitGate.EnforceAsync(rateLimiter,
            [new RateLimitPartition(RateLimitKeys.TwoFactorSetupUser(request.ActorId),
                _options.RateLimitTwoFactorSetupMax,
                TimeSpan.FromMinutes(_options.RateLimitTwoFactorSetupWindowMinutes))],
            cancellationToken);
        if (rateLimit is { } denied)
        {
            return Result.Failure<TwoFactorSetupStarted>(denied);
        }

        var user = await users.GetByIdAsync(UserId.From(request.ActorId), cancellationToken);
        if (user is null)
        {
            // Actor inexistente (token de otra época): 401 uniforme, sin revelar existencias.
            return Result.Failure<TwoFactorSetupStarted>(AuthErrors.InvalidCredentials);
        }

        if (user.TwoFactorEnabled)
        {
            return Result.Failure<TwoFactorSetupStarted>(AuthErrors.TwoFactorAlreadyEnabled);
        }

        var base32Secret = PortGuards.Required(secretGenerator).GenerateBase32Secret();

        // Etiqueta con escape: el VO Email admite ':' en la parte local, que rompería el
        // formato otpauth://totp/{issuer}:{label} — se codifica la etiqueta completa.
        var label = Uri.EscapeDataString($"Fixedfy:{user.Email.Value}");
        var otpauthUri =
            $"otpauth://totp/{label}?secret={base32Secret}&issuer=Fixedfy&algorithm=SHA1&digits=6&period=30";

        var cipher = PortGuards.Required(secretProtector).Protect(base32Secret);
        var secretResult = TwoFactorSecret.Create(cipher);
        if (secretResult.IsFailure)
        {
            return Result.Failure<TwoFactorSetupStarted>(secretResult.Error);
        }

        // Regla de dominio: rechaza si ya habilitado, SOBRESCRIBE un enrolamiento pendiente
        // anterior (regla §6-1: como máximo uno).
        var enrollment = user.BeginTwoFactorEnrollment(secretResult.Value, clock);
        if (enrollment.IsFailure)
        {
            return Result.Failure<TwoFactorSetupStarted>(TwoFactorErrorMapper.Map(enrollment.Error));
        }

        await users.SaveChangesAsync(cancellationToken);
        await PublishDomainEventsAsync(user, cancellationToken);

        return Result.Success(new TwoFactorSetupStarted(base32Secret, otpauthUri));
    }

    private async Task PublishDomainEventsAsync(User user, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();
    }
}
