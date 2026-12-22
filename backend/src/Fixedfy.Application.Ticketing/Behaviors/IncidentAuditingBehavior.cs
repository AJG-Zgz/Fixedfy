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
/// Acciones (families de incidencias, misma tabla <c>AuditLogs</c>): 006 —
/// <c>IncidentCreated</c>/<c>IncidentCreateFailed</c>; 007 — <c>IncidentStateChanged</c> (diff
/// <c>{from,to}</c>)/<c>IncidentTransitionFailed</c>, <c>IncidentAssigned</c> (diff
/// <c>{assigned-to}</c>, solo ids)/<c>IncidentAssignFailed</c> y <c>IncidentCommented</c>
/// (SIN el body: solo longitud + marca interna)/<c>IncidentCommentFailed</c> — todas con
/// <c>failureReason</c> forense en la variante Failed (patrón de 002/003/005). Las LECTURAS
/// (<c>ListIncidentsQuery</c>/<c>GetIncidentQuery</c>) no se auditan (§9, patrón de 005). El
/// diff contiene SOLO referencia/título/ids de categoría y prioridad, estados y ids de
/// asignado/comentario — y el título del intento fallido de creación solo como LONGITUD
/// (BE-AUD-01 de 017: el texto libre del usuario jamás entra en el diff, patrón bodyLength):
/// SIN descripción Markdown NI bodies (contenido libre del usuario — riesgo de PII y tamaño) y
/// SIN emails (los diffs usan ids, D8). El tenant sale SIEMPRE de
/// <see cref="ITenantContext"/>; el actor, del campo <c>ActorId</c> del comando que la Api
/// resuelve desde el token.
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
        // 006: creación (success/failure forense).
        if (request is CreateIncidentCommand create)
        {
            return DescribeCreate(create, response);
        }

        // 007 US-1: transición de estado (diff {from,to} — D4: el timeline lo proyecta).
        if (request is TransitionIncidentCommand transition)
        {
            return DescribeTransition(transition, response);
        }

        // 007 US-2: asignación manual/round-robin (diff {assigned-to} — solo ids, D8).
        if (request is AssignIncidentCommand assign)
        {
            return DescribeAssign(assign, response);
        }

        // 007 US-3: comentario (SIN el body — PII; solo longitud + marca interna, §10).
        if (request is AddIncidentCommentCommand comment)
        {
            return DescribeComment(comment, response);
        }

        // 008 US-1: subida de adjunto (diff {attachment-id, file-name-saneado, size-bytes} —
        // JAMÁS el contenido, §10/D9).
        if (request is UploadIncidentAttachmentCommand upload)
        {
            return DescribeAttachment(upload, response);
        }

        // Lecturas (y cualquier comando futuro que no toque incidencias): sin auditoría.
        return null;
    }

    private IncidentAuditLogEntry DescribeCreate(CreateIncidentCommand create, TResponse response)
    {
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

            // El diff registra el INTENTO (ids + failureReason) sin referencia resultante.
            // BE-AUD-01 (017): el título del intento fallido es TEXTO LIBRE del usuario (sin
            // validar contra el VO) — jamás entra en el diff (patrón bodyLength del comentario):
            // solo su longitud, valor forense acotado y sin contenido.
            diff = Truncate(Serialize(new
            {
                titleLength = create.Title?.Trim().Length ?? 0,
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

    private IncidentAuditLogEntry DescribeTransition(TransitionIncidentCommand transition, TResponse response)
    {
        var result = response as Result<IncidentTransitioned>;
        var success = result is { IsSuccess: true };

        string diff;
        string? entityId;
        if (success)
        {
            // Diff {from,to} (spec 007 §10/D4): el timeline del detalle lo proyecta. Los estados
            // son valores del VO acotado (4 valores) — sin PII y acotados por diseño.
            var transitioned = result!.Value;
            entityId = transitioned.Incident.Id.Value.ToString();
            diff = Truncate(Serialize(new
            {
                from = transitioned.From,
                to = transitioned.Incident.Status.Value,
            }));
        }
        else
        {
            entityId = null;

            // Intento forense: incidente, target pedido y razón (códigos, sin PII). La perdedora
            // de una carrera (guard 0 filas) también queda auditada con su razón.
            diff = Truncate(Serialize(new
            {
                incidentId = transition.IncidentId,
                to = transition.TargetStatus,
                failureReason = result?.Error.Code,
            }));
        }

        return new IncidentAuditLogEntry(
            tenantContext.TenantId,
            transition.ActorId,
            success ? "IncidentStateChanged" : "IncidentTransitionFailed",
            "Incident",
            entityId,
            diff,
            clock.UtcNow);
    }

    private IncidentAuditLogEntry DescribeAssign(AssignIncidentCommand assign, TResponse response)
    {
        var result = response as Result<Incident>;
        var success = result is { IsSuccess: true };

        string diff;
        string? entityId;
        if (success)
        {
            // Diff {assigned-to} (spec 007 §10): SOLO el Guid opaco del asignado (ids, no emails).
            var incident = result!.Value;
            entityId = incident.Id.Value.ToString();
            diff = Truncate(Serialize(new
            {
                assignedTo = incident.AssignedTo?.Value,
            }));
        }
        else
        {
            entityId = null;

            diff = Truncate(Serialize(new
            {
                incidentId = assign.IncidentId,
                auto = assign.Auto,
                assigneeId = assign.AssigneeId,
                failureReason = result?.Error.Code,
            }));
        }

        return new IncidentAuditLogEntry(
            tenantContext.TenantId,
            assign.ActorId,
            success ? "IncidentAssigned" : "IncidentAssignFailed",
            "Incident",
            entityId,
            diff,
            clock.UtcNow);
    }

    private IncidentAuditLogEntry DescribeComment(AddIncidentCommentCommand comment, TResponse response)
    {
        var result = response as Result<IncidentComment>;
        var success = result is { IsSuccess: true };

        // SIN el body NUNCA (contenido libre del usuario — PII y tamaño): solo longitud del texto
        // ya recortado y la marca interna (condiciona la visibilidad en lectura, D9).
        var bodyLength = comment.Body?.Trim().Length ?? 0;

        string diff;
        string? entityId;
        if (success)
        {
            entityId = comment.IncidentId.ToString(); // el timeline es por INCIDENTE (D4)
            diff = Truncate(Serialize(new
            {
                commentId = result!.Value.Id.Value,
                isInternal = comment.IsInternal,
                bodyLength,
            }));
        }
        else
        {
            entityId = null;

            diff = Truncate(Serialize(new
            {
                incidentId = comment.IncidentId,
                isInternal = comment.IsInternal,
                bodyLength,
                failureReason = result?.Error.Code,
            }));
        }

        return new IncidentAuditLogEntry(
            tenantContext.TenantId,
            comment.ActorId,
            success ? "IncidentCommented" : "IncidentCommentFailed",
            "Incident",
            entityId,
            diff,
            clock.UtcNow);
    }

    /// <summary>
    /// Subida de adjunto (spec 008, §10): en éxito, diff <c>{attachmentId, fileName, sizeBytes}</c>
    /// — el nombre es el YA SANEADO que se persistió (el saneado ocurre ANTES de Domain, de modo
    /// que el diff registra el dato persistido) y el tamaño son los bytes medidos; JAMÁS el
    /// contenido del fichero. En fallo, intento forense CON el content-type declarado (de la
    /// allowlist, acotado) y la razón, pero SIN el nombre: en un intento fallido el nombre es
    /// contenido hostil no saneado (path traversal, relleno) y no se persiste (decisión T2).
    /// El entityId es el INCIDENTE (el timeline D4 es por incidente; el diff de la subida
    /// alimenta esa proyección).
    /// </summary>
    private IncidentAuditLogEntry DescribeAttachment(UploadIncidentAttachmentCommand upload, TResponse response)
    {
        var result = response as Result<Attachment>;
        var success = result is { IsSuccess: true };

        string diff;
        string? entityId;
        if (success)
        {
            var attachment = result!.Value;
            entityId = upload.IncidentId.ToString();
            diff = Truncate(Serialize(new
            {
                attachmentId = attachment.Id.Value,
                fileName = attachment.FileName.Value, // ya saneado (persistido saneado, D8)
                sizeBytes = attachment.SizeBytes,
            }));
        }
        else
        {
            entityId = null;

            diff = Truncate(Serialize(new
            {
                incidentId = upload.IncidentId,
                contentType = upload.DeclaredContentType, // de la allowlist (validador FV): acotado
                failureReason = result?.Error.Code,
            }));
        }

        return new IncidentAuditLogEntry(
            tenantContext.TenantId,
            upload.ActorId,
            success ? "IncidentAttachmentAdded" : "IncidentAttachmentFailed",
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
