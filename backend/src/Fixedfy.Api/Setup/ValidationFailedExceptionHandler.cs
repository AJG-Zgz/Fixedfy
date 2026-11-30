using Fixedfy.Application.Messaging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Mapeo <see cref="ValidationFailedException"/> → <c>400 application/problem+json</c> con
/// <c>{ "code": "ValidationFailed", "errors": { campo-kebab: ["mensaje"] } }</c> (plan §10,
/// tarea 4.4). Mismo mecanismo y lecciones verificadas que el handler de cuota (4.2):
/// ExceptionHandlerMiddleware fija 500 ANTES despachar y el writer no toca el status HTTP ⇒ el
/// 400 se afirma antes de escribir; los títulos localizados y el trace-id los aporta
/// <see cref="ProblemDetailsSetup.Customize"/> (T2.7).
/// </summary>
/// <remarks>
/// <para>
/// Claves de <c>errors</c> en kebab-case con la MISMA política JSON global
/// (<see cref="JsonSetup.Naming"/>, convención AGENTS §4): el miembro C# nunca asoma al contrato.
/// Un propertyName anidado de FluentValidation ("Address.City") queda también kebab-casing por la
/// misma función; consistente y estable.
/// </para>
/// <para>
/// Los MENSAJES de validator sí llegan al cliente (es el input del propio llamador). Al log va
/// únicamente lo que registró el behavior — nombres de campo y conteo —: el mensaje de esta
/// excepción es genérico por diseño (ValidationFailedException), así que el log de
/// ExceptionHandlerMiddleware en .NET 8 no puede arrastrar PII.
/// </para>
/// </remarks>
internal sealed class ValidationFailedExceptionHandler(IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    /// <summary>Extensión RFC 7807 con los errores agrupados por campo.</summary>
    internal const string ErrorsExtension = "errors";

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (exception is not ValidationFailedException validation)
        {
            return false;
        }

        var context = new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
            },
            Exception = exception,
        };

        context.ProblemDetails.Extensions["code"] = validation.Code;
        context.ProblemDetails.Extensions[ErrorsExtension] = BuildKebabErrors(validation.Errors);

        ProblemDetailsSetup.Customize(context);

        // Lección net8 (verificada en 4.2): el status denegado debe fijarse ANTES de escribir.
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;

        await problemDetailsService.WriteAsync(context);
        return true;
    }

    /// <summary>Agrupación campo→mensajes (distintivos, orden de aparición) con clave kebab-case.</summary>
    internal static Dictionary<string, string[]> BuildKebabErrors(IReadOnlyList<ValidationError> errors)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var error in errors)
        {
            var field = JsonSetup.Naming.ConvertName(error.Field);
            if (!grouped.TryGetValue(field, out var messages))
            {
                messages = [];
                grouped[field] = messages;
            }

            if (!messages.Contains(error.Message, StringComparer.Ordinal))
            {
                messages.Add(error.Message);
            }
        }

        return grouped.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }
}
