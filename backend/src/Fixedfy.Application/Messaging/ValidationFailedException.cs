namespace Fixedfy.Application.Messaging;

/// <summary>
/// Error individual de validación de forma (tarea 4.4). <see cref="Field"/> conserva el nombre
/// .NET del miembro: la capa Api lo convierte a kebab-case en el ProblemDetails (convención
/// AGENTS §4), manteniendo Application libre de conocimiento HTTP.
/// </summary>
/// <param name="Field">Propiedad del request que incumplió la regla.</param>
/// <param name="Message">Mensaje del validator (va SOLO en la respuesta al cliente; nunca al log).</param>
public sealed record ValidationError(string Field, string Message);

/// <summary>
/// Excepción tipada del pipeline cuando <see cref="ValidationBehavior{TRequest,TResponse}"/>
/// encuentra fallos de validación (plan §2: "un fallo de validación aborta el handler y se mapea
/// a 400 RFC7807"; plan §10: "produce ValidationFailed mapeado a 400").
/// </summary>
/// <remarks>
/// DESVIACIÓN documentada (decisión del implementador, avalada por el brief 4.4): se lanza esta
/// excepción PROPIA con estructura <c>Code/Errors</c> en lugar de propagar
/// <c>FluentValidation.ValidationException</c>: (1) el contrato HTTP necesita
/// <c>{ "code": "ValidationFailed", "errors": { campo: [...] } }</c> y acoplar el mapeo al tipo de
/// un paquete externo mezclaría contrato con librería; (2) en .NET 8 el
/// <c>ExceptionHandlerMiddleware</c> loggea el MENSAJE de la excepción, y el mensaje por defecto de
/// FluentValidation concatena valores de campo ({PropertyValue}: PII potencial): aquí el mensaje es
/// siempre genérico y los valores viajan solo en <see cref="Errors"/>, que la Api vierte al
/// cliente (su propio input) y NUNCA al log.
/// </remarks>
public sealed class ValidationFailedException : Exception
{
    /// <summary>Código estable del contrato de error.</summary>
    public const string ProblemCode = "ValidationFailed";

    /// <summary>
    /// Crea el fallo con la lista de errores agregada de todos los validators del request.
    /// </summary>
    /// <param name="errors">Errores (campo + mensaje); nunca vacío.</param>
    public ValidationFailedException(IReadOnlyList<ValidationError> errors)
        : base($"Validación fallida: {errors.Count} error(es) de forma en la solicitud.")
        => Errors = errors ?? throw new ArgumentNullException(nameof(errors));

    /// <summary>Errores agregados, en el orden de evaluación de los validators.</summary>
    public IReadOnlyList<ValidationError> Errors { get; }

    /// <summary>Código del contrato: <see cref="ProblemCode"/>.</summary>
    public string Code => ProblemCode;
}
