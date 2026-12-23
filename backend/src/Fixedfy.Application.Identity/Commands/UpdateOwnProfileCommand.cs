using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Actualización del perfil PROPIO (spec 009, D5 — toque mínimo en Identity): hoy el único
/// campo del perfil es el idioma preferido <c>preferred-language</c> (allowlist
/// <see cref="User.AllowedPreferredLanguages"/>), que consume el job de entrega de email para
/// elegir la plantilla i18n (US-3). El <paramref name="UserId"/> sale SIEMPRE del access token
/// validado (patrón <see cref="ChangeOwnPasswordCommand"/>); ningún identificador del cuerpo es
/// autoridad (AGENTS §15). La regla vive en Domain (<see cref="User.UpdatePreferredLanguage"/>);
/// el validador FluentValidation anticipa la forma → 400 (la regla del Domain queda como segunda
/// barrera defensiva).
/// </summary>
public sealed record UpdateOwnProfileCommand(Guid UserId, string? PreferredLanguage) : ICommand<Result>;

public sealed class UpdateOwnProfileCommandValidator : AbstractValidator<UpdateOwnProfileCommand>
{
    public UpdateOwnProfileCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();

        // Forma del contrato (400 ValidationFailed): no vacío y DENTRO de la allowlist es/en —
        // la MISMA allowlist del Domain (fuente única; el handler re-valida por el agregado).
        RuleFor(x => x.PreferredLanguage)
            .NotEmpty()
            .Must(language => language is not null
                && User.AllowedPreferredLanguages.Contains(language.Trim().ToLowerInvariant(), StringComparer.Ordinal))
            .WithMessage("Preferred language must be one of: es, en.");
    }
}

public sealed class UpdateOwnProfileCommandHandler(
    IUserRepository users)
    : IRequestHandler<UpdateOwnProfileCommand, Result>
{
    public async Task<Result> Handle(UpdateOwnProfileCommand request, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(UserId.From(request.UserId), cancellationToken);
        if (user is null)
        {
            // El actor del token jamás debería faltar (la política de sesión exige membership
            // activa): 401 defensivo con el patrón de ChangeOwnPassword, sin oráculo.
            return Result.Failure(AuthErrors.InvalidCredentials);
        }

        // Invariante en DOMAIN (allowlist es/en; segunda barrera tras el validador).
        var updateResult = user.UpdatePreferredLanguage(request.PreferredLanguage);
        if (updateResult.IsFailure)
        {
            return updateResult;
        }

        // Commit del caso de uso (patrón del contexto: SaveChangesAsync del repos compartido).
        await users.SaveChangesAsync(cancellationToken);

        // Sin evento de dominio ni auditoría adicional: cambio de preferencia propio, sin PII y
        // sin efecto en autorización (decisión documentada de T3).
        return Result.Success();
    }
}
