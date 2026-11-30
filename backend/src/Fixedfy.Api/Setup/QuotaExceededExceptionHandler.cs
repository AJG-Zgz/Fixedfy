using Fixedfy.Application.Ports;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Mapeo <see cref="QuotaExceededException"/> → <c>403 application/problem+json</c> con la
/// extensión <c>code: "QuotaExceeded"</c> (delta <c>quota-guard</c> "Cuota superada en mock";
/// AGENTS.md §6). Registrado como <c>IExceptionHandler</c> (.NET 8), que
/// <c>UseExceptionHandler()</c> recorre antes del manejo por defecto.
/// </summary>
/// <remarks>
/// El título/descripción localizados y el <c>trace-id</c> los aplica <see cref="ProblemDetailsSetup.Customize"/>
/// explícitamente: así el contrato de cuota es idéntico al de los demás códigos (T2.7) sin depender
/// de si el writer interno invoca o no la personalización. El cuerpo NO filtra umbrales ni el
/// proveedor (Mock/Stripe): solo el código estable y el correlacionador.
/// </remarks>
internal sealed class QuotaExceededExceptionHandler(IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (exception is not QuotaExceededException quota)
        {
            return false;
        }

        var context = new ProblemDetailsContext
        {
            HttpContext = httpContext,
            // Sin Type propia: la deja en about:blank (RFC 9457). Verificado empíricamente que el
            // DefaultProblemDetailsWriter de .NET 8 IGNORA problemas con type absoluto externo
            // (lo reserva para el pipeline MVC: HttpApiProblemDetailsWriter la rechaza por
            // content-negotiation y NothingHandler no escribe) → el status salía reescrito a 500.
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
            },
            Exception = exception,
        };

        // Código estable del contrato (AGENTS §6): los consumers del JSON leen «code», no el type.
        context.ProblemDetails.Extensions["code"] = quota.Code;

        // Localización ES/EN + trace-id, la misma ruta que los códigos convencionales de spec 001.
        ProblemDetailsSetup.Customize(context);

        // CRÍTICO (verificado empíricamente en net8): ExceptionHandlerMiddleware fija 500 en
        // ProcessException ANTES de despachar a los IExceptionHandler, y el ProblemDetailsWriter
        // solo serializa el cuerpo (no toca el status HTTP). El status denegado debe afirmarse
        // AQUÍ, antes de escribir; después de escribir ya es tarde (response iniciada).
        httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;

        await problemDetailsService.WriteAsync(context);

        return true;
    }
}
