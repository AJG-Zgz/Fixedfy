using System.Text.Json;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using MediatR;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Behaviors;

/// <summary>
/// Auditoría transversal del pipeline MediatR para los casos de uso de la taxonomía (spec 005,
/// §9). REPLICA el patrón de <c>Application.Identity.Behaviors.AuditingBehavior</c> (un
/// behavior que describe cada comando por tipo y escribe la entrada al final del pipeline) con
/// un puerto PROPIO, <see cref="ITaxonomyAuditLogger"/>, porque el contexto Ticketing NO
/// referencia a Identity (spec §3): el mecanismo es idéntico y los casos de Identity quedan
/// intactos.
/// <para>
/// Acciones: <c>CategoryCreated</c>/<c>CategoryUpdated</c>/<c>PriorityCreated</c>/
/// <c>PriorityUpdated</c> en éxito, con la variante <c>…Failed</c> + <c>failureReason</c> en
/// el diff para los intentos fallidos (valor forense, patrón de 002/003) y
/// <c>TaxonomySeeded</c> para la semilla perezosa D3 (solo cuando ESTA petición sembró).
/// Lecturas sin semilla: sin auditoría (§9). El diff contiene únicamente datos de taxonomía
/// ACOTADOS (longitudes de name/description, orden, estado y valores previos/persistidos de los
/// updates — BE-AUD-01 de 017: el TEXTO LIBRE del usuario jamás entra en el diff, patrón
/// bodyLength): sin PII — la taxonomía no la contiene por diseño (§9). El tenant sale SIEMPRE de <see cref="ITenantContext"/>; el actor, del campo
/// <c>ActorId</c> del comando/query que la Api resuelve desde el token.
/// </para>
/// </summary>
/// <remarks>
/// El límite del diff replica la columna <c>AuditLogs.Diff</c> (2048) porque T3 persiste en la
/// misma tabla. A diferencia del behavior de 002/003, aquí el truncado con capado recursivo es
/// innecesario: los valores del diff están ACOTADOS POR LOS VOs de dominio (nombre ≤100,
/// descripción ≤500, juego semilla de 5 entradas), de modo que el diff jamás excede el límite;
/// si algo escapara a ese razonamiento se persiste un marcador compacto SIEMPRE JSON válido.
/// </remarks>
public sealed class TaxonomyAuditingBehavior<TRequest, TResponse>(
    ITaxonomyAuditLogger auditLogger,
    ITenantContext tenantContext,
    DateTimeProvider clock) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>Límite de la columna <c>AuditLogs.Diff</c> (misma tabla que el pipeline de 002/003).</summary>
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

    private TaxonomyAuditLogEntry? Describe(TRequest request, TResponse response)
    {
        var tenantId = tenantContext.TenantId;

        switch (request)
        {
            case CreateCategoryCommand create:
                {
                    var result = response as Result<Category>;
                    var success = result is { IsSuccess: true };

                    // BE-AUD-01 (017): el nombre es TEXTO LIBRE del usuario — el diff registra su
                    // LONGITUD (patrón bodyLength), jamás el contenido (único diff del create,
                    // cubre éxito y fallo).
                    var nameLength = create.Name?.Trim().Length ?? 0;

                    var diff = Truncate(Serialize(new
                    {
                        nameLength,
                        failureReason = success ? null : result?.Error.Code,
                    }));

                    return new TaxonomyAuditLogEntry(
                        tenantId,
                        create.ActorId,
                        success ? "CategoryCreated" : "CategoryCreateFailed",
                        "Category",
                        success ? result!.Value.Id.Value.ToString() : null,
                        diff,
                        clock.UtcNow);
                }

            case UpdateCategoryCommand update:
                {
                    var result = response as Result<UpdatedCategory>;
                    var success = result is { IsSuccess: true };

                    // Diff old→new SOLO de los campos presentes en el PATCH (patrón ManagedUser);
                    // en fallo, el diff registra el INTENTO (campo + failureReason) sin valor resultante.
                    object payload;
                    if (success)
                    {
                        var value = result!.Value;
                        payload = new
                        {
                            name = update.Name is not null
                                ? new { previous = value.PreviousName, current = value.Category.Name.Value }
                                : null,
                            description = update.Description is not null
                                ? new { previous = value.PreviousDescription, current = value.Category.Description?.Value }
                                : null,
                            isActive = update.IsActive is not null
                                ? new { previous = value.PreviousIsActive, current = value.Category.IsActive }
                                : null,
                        };
                    }
                    else
                    {
                        // BE-AUD-01 (017): en fallo el payload es el INTENTO — el nombre y la
                        // descripción son TEXTO LIBRE del usuario: solo su longitud (patrón
                        // bodyLength), jamás el contenido.
                        payload = new
                        {
                            nameLength = update.Name?.Trim().Length ?? 0,
                            descriptionLength = update.Description?.Trim().Length ?? 0,
                            isActive = update.IsActive,
                            failureReason = result?.Error.Code,
                        };
                    }

                    var diff = Truncate(Serialize(payload));

                    return new TaxonomyAuditLogEntry(
                        tenantId,
                        update.ActorId,
                        success ? "CategoryUpdated" : "CategoryUpdateFailed",
                        "Category",
                        update.CategoryId.ToString(),
                        diff,
                        clock.UtcNow);
                }

            case CreatePriorityCommand create:
                {
                    var result = response as Result<Priority>;
                    var success = result is { IsSuccess: true };

                    // BE-AUD-01 (017): el nombre es TEXTO LIBRE del usuario — solo su longitud
                    // (patrón bodyLength); el sortOrder es un entero acotado, no contenido libre.
                    var nameLength = create.Name?.Trim().Length ?? 0;

                    var diff = Truncate(Serialize(new
                    {
                        nameLength,
                        sortOrder = create.SortOrder,
                        failureReason = success ? null : result?.Error.Code,
                    }));

                    return new TaxonomyAuditLogEntry(
                        tenantId,
                        create.ActorId,
                        success ? "PriorityCreated" : "PriorityCreateFailed",
                        "Priority",
                        success ? result!.Value.Id.Value.ToString() : null,
                        diff,
                        clock.UtcNow);
                }

            case UpdatePriorityCommand update:
                {
                    var result = response as Result<UpdatedPriority>;
                    var success = result is { IsSuccess: true };

                    object payload;
                    if (success)
                    {
                        var value = result!.Value;
                        payload = new
                        {
                            name = update.Name is not null
                                ? new { previous = value.PreviousName, current = value.Priority.Name.Value }
                                : null,
                            sortOrder = update.SortOrder is not null
                                ? new { previous = value.PreviousSortOrder, current = value.Priority.SortOrder.Value }
                                : null,
                            isActive = update.IsActive is not null
                                ? new { previous = value.PreviousIsActive, current = value.Priority.IsActive }
                                : null,
                        };
                    }
                    else
                    {
                        // BE-AUD-01 (017): en fallo el payload es el INTENTO — el nombre es TEXTO
                        // LIBRE del usuario: solo su longitud (patrón bodyLength), jamás el contenido.
                        payload = new
                        {
                            nameLength = update.Name?.Trim().Length ?? 0,
                            sortOrder = update.SortOrder,
                            isActive = update.IsActive,
                            failureReason = result?.Error.Code,
                        };
                    }

                    var diff = Truncate(Serialize(payload));

                    return new TaxonomyAuditLogEntry(
                        tenantId,
                        update.ActorId,
                        success ? "PriorityUpdated" : "PriorityUpdateFailed",
                        "Priority",
                        update.PriorityId.ToString(),
                        diff,
                        clock.UtcNow);
                }

            // Semilla perezosa D3: SOLO la petición que sembró audita (el perdedor de la
            // carrera relee con SeededNames vacío y no emite auditoría — idempotente, US-1).
            case ListCategoriesQuery query:
                return DescribeSeed(query.ActorId, response as Result<CategoryList>, list => list.SeededNames, "Category");

            case ListPrioritiesQuery query:
                return DescribeSeed(query.ActorId, response as Result<PriorityList>, list => list.SeededNames, "Priority");

            default:
                return null;
        }
    }

    /// <summary>
    /// US-1: la entrada de auditoría describe el conjunto sembrado (acción agregada,
    /// <c>EntityId</c> null; los nombres semilla son datos del tenant, no PII).
    /// </summary>
    private TaxonomyAuditLogEntry? DescribeSeed<TList>(
        Guid actorId,
        Result<TList>? response,
        Func<TList, IReadOnlyList<string>> seededNames,
        string entity)
    {
        if (response is not { IsSuccess: true } success
            || seededNames(success.Value).Count == 0)
        {
            return null;
        }

        var diff = Truncate(Serialize(new
        {
            seeded = seededNames(success.Value).ToArray(),
        }));

        return new TaxonomyAuditLogEntry(
            tenantContext.TenantId,
            actorId,
            "TaxonomySeeded",
            entity,
            EntityId: null,
            diff,
            clock.UtcNow);
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value);

    /// <summary>
    /// Los VOs de dominio acotan todos los valores del diff (nombre ≤100, descripción ≤500,
    /// semilla de 5 entradas): el límite de columna es inalcanzable; si algo escapara, se
    /// persiste un marcador compacto SIEMPRE JSON válido (nunca un diff corrupto).
    /// </summary>
    private static string Truncate(string json) =>
        json.Length <= MaxDiffLength ? json : """{"diffTruncated":true}""";
}
