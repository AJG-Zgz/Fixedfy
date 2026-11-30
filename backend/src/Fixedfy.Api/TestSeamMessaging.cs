using Fixedfy.Application.Messaging;
using FluentValidation;
using MediatR;

namespace Fixedfy.Api;

/// <summary>
/// Contratos del seam de validación CQRS (tarea 4.4). Viven en Api porque el producto de spec 001
/// NO debe contener endpoints artificiales de validación (plan §4): solo se ejercitan tras el
/// group <c>/__test-only</c>, gated por <c>Testing:FaultEndpoint=true</c> y jamás en Production.
/// Los tipos están siempre compilados (mismo criterio que los lambdas del seam existentes): sin la
/// bandera no hay ninguna ruta alcanzable que los use.
/// </summary>
/// <remarks>
/// Representan el patrón real de spec 003+: <see cref="ICommand{TResponse}"/> marker +
/// <c>AbstractValidator</c> junto al caso de uso + handler delgado. Los valores nullable permiten
/// forzar los dos caminos (fallo de forma / éxito) desde HTTP sin tocar datos.
/// </remarks>
internal sealed record SeamValidationCommand(string? Email, string? DisplayName) : ICommand<string>;

/// <summary>Validator de forma del comando del seam: email válido y nombre no vacío (≤50).</summary>
internal sealed class SeamValidationCommandValidator : AbstractValidator<SeamValidationCommand>
{
    public SeamValidationCommandValidator()
    {
        RuleFor(command => command.Email)
            .NotEmpty()
            .EmailAddress();

        RuleFor(command => command.DisplayName)
            .NotEmpty()
            .MaximumLength(50);
    }
}

/// <summary>
/// Handler marcador: NUNCA debe correr con un comando inválido (la aserción central de 4.3 es que
/// el 400 no contiene su eco). Devuelve una constante de texto — sin datos, sin persistencia (P1).
/// </summary>
internal sealed class SeamValidationCommandHandler : IRequestHandler<SeamValidationCommand, string>
{
    /// <summary>Eco esperado solo cuando la validación pasó.</summary>
    internal const string ExecutedMarker = "handler-ejecutado";

    public Task<string> Handle(SeamValidationCommand request, CancellationToken cancellationToken)
        => Task.FromResult(ExecutedMarker);
}
