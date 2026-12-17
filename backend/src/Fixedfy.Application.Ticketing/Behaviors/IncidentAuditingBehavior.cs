using System.Text.Json;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using MediatR;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Behaviors;

/// <summary>
/// Auditoría transversal del pipeline MediatR para los casos de uso de incidencias (spec 006,
/// §8/§9). REPLICA el patrón del <c>TaxonomyAuditingBehavior</c> de 005 (un behavior que describe
/// cada comando por tipo y escribe la entrada al final del pipeline) con un puerto PROPIO,
/// <see cref="IIncidentAuditLogger"/> — el behavior y el logger de taxonomía quedan INTACTOS
/// (misma tabla <c>AuditLogs</c>, otra familia de acciones).
/// <para>
/// Acciones: <c>IncidentCreated</c> en éxito y <c>IncidentCreateFailed</c> en fallo (con el
/// <c>failureReason</c> forense, patrón de 002/003/005). Las LECTURAS
/// (<c>ListIncidentsQuery</c>/<c>GetIncidentQuery</c>) no se auditan (§9, patrón de 005). El
/// diff contiene SOLO referencia/título/ids de categoría y prioridad: SIN descripción Markdown
/// (contenido libre del usuario — riesgo de PII y tamaño) y SIN emails (los diffs usan ids,
/// D8). El tenant sale SIEMPRE de <see cref="ITenantContext"/>; el actor, del campo
/// <c>ActorId</c> del comando que la Api resuelve desde el token.
/// </para>
/// </summary>
/// <remarks>
/// El límite del diff replica la columna <c>AuditLogs.Diff</c> (2048) porque T3 persiste en la
/// misma tabla. Como en el behavior de 005, el truncado con capado recursivo es innecesario:
/// los valores del diff están ACOTADOS POR LOS VOs de dominio (título ≤150, referencia ≤14,
/// Guids), de modo que el diff jamás excede el límite; si algo escapara a ese razonamiento se
/// persiste un marcador compacto SIEMPRE JSON válido.
/// </remarks>
public sealed class IncidentAuditingBehavior<TRequest, TResponse>(
    IIncidentAuditLogger auditLogger,
    ITenantContext tenantContext,
    DateTimeProvider clock) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Límite de la columna <c>AuditLogs.Diff</c> (misma tabla que el pipeline de 002/003/005).</summary>
    public const int MaxDiffLength = 2048;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var response = await next();

        var entry = Describe(request, response);
        if (entry is null)
        {
            return response;
        }

        await auditLogger.LogAsync(entry, cancellationToken);

        return response;
    }

    private IncidentAuditLogEntry? Describe(TRequest request, TResponse response)
    {
        if (request is not CreateIncidentCommand create)
        {
            // Lecturas (y cualquier comando futuro que no toque incidencias): sin auditoría.
            return null;
        }

        var result = response as Result<Incident>;
        var success = result is { IsSuccess: true };

        string diff;
        string? entityId;
        if (success)
        {
            var incident = result!.Value;
            entityId = incident.Id.Value.ToString();

            // Sin PII: título (contenido acotado por el VO), referencia y ids de taxonomía.
            diff = Truncate(Serialize(new
            {
                reference = incident.Reference.Value,
                title = incident.Title.Value,
                categoryId = incident.CategoryId.Value,
                priorityId = incident.PriorityId.Value,
            }));
        }
        else
        {
            entityId = null;

            // El diff registra el INTENTO (título/ids + failureReason) sin referencia resultante.
            diff = Truncate(Serialize(new
            {
                title = create.Title,
                categoryId = create.CategoryId,
                priorityId = create.PriorityId,
                failureReason = result?.Error.Code,
            }));
        }

        return new IncidentAuditLogEntry(
            tenantContext.TenantId,
            create.ActorId,
            success ? "IncidentCreated" : "IncidentCreateFailed",
            "Incident",
            entityId,
            diff,
            clock.UtcNow);
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value);

    /// <summary>
    /// Los VOs de dominio acotan los valores del diff (título ≤150, referencia ≤14, Guids): el
    /// límite de columna es inalcanzable; si algo escapara, se persiste un marcador compacto
    /// SIEMPRE JSON válido (nunca un diff corrupto).
    /// </summary>
    private static string Truncate(string json) =>
        json.Length <= MaxDiffLength ? json : """{"diffTruncated":true}""";
}
