using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Fixedfy.Application.Messaging;

/// <summary>
/// Behavior global del pipeline MediatR (tarea 4.4; plan §2 y §D1): ejecuta los
/// <see cref="IValidator{TRequest}"/> registrados para el request — Commands Y Queries — ANTES de
/// despachar al handler. Con cualquier fallo aborta (el handler NUNCA corre) y lanza
/// <see cref="ValidationFailedException"/>, que la Api mapea a <c>400</c> RFC 7807.
/// </summary>
/// <remarks>
/// <para>
/// Propio, sin paquetes comunitarios (plan §D1 — <c>FluentValidation.MediatR</c> está
/// descontinuado). Es PUREZA-NEUTRO: solo depende de FluentValidation/MediatR/Logging.Abstractions;
/// el guard de capas 3.1 sigue en verde (ni EF Core ni ASP.NET Core entran en Application).
/// </para>
/// <para>
/// <b>Logging sin PII (AGENTS §8/§10)</b>: se registran únicamente el tipo de request, el conteo y
/// los NOMBRES de campo. Nunca valores de campo ni mensajes de validator: estos últimos pueden
/// contener el input del usuario (p. ej. el intent de email inválido) y solo viajan en la
/// respuesta al propio cliente. La correlación (traceId) la aporta el enriquecedor de Serilog del
/// request; el behavior no manipura el contexto HTTP.
/// </para>
/// <para>
/// Los validadores de invariantes de dominio NO van aquí: <c>ValidationBehavior</c> valida FORMA
/// de entrada (AGENTS §13); las reglas de negocio viven en Domain y sus violaciones son 422.
/// </para>
/// </remarks>
/// <param name="validators">Validators registrados para el tipo de request (puede estar vacío).</param>
/// <param name="logger">Logger categorizado del behavior.</param>
public sealed class ValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators,
    ILogger<ValidationBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Campo de log con la lista de nombres de campo fallidos (sin valores).</summary>
    internal const string FieldsLogField = "validationFields";

    /// <inheritdoc />
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        var errors = await CollectErrorsAsync(request, cancellationToken);

        if (errors.Count > 0)
        {
            // SIN PII: tipo, conteo y nombres de campo. Ni valores ni mensajes de validator.
            logger.LogWarning(
                "Validación de forma fallida para {RequestType}: {ErrorCount} error(es) en los campos {Fields}",
                typeof(TRequest).Name,
                errors.Count,
                errors.Select(error => error.Field).Distinct(StringComparer.Ordinal).ToArray());

            throw new ValidationFailedException(errors);
        }

        return await next();
    }

    private async Task<List<ValidationError>> CollectErrorsAsync(TRequest request, CancellationToken cancellationToken)
    {
        List<ValidationError>? errors = null;

        // ValidationContext único por request; los validators son independientes entre sí.
        var context = new ValidationContext<TRequest>(request);

        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(context, cancellationToken);
            if (result.IsValid)
            {
                continue;
            }

            errors ??= [];
            foreach (var failure in result.Errors)
            {
                errors.Add(new ValidationError(failure.PropertyName, failure.ErrorMessage));
            }
        }

        return errors ?? [];
    }
}
