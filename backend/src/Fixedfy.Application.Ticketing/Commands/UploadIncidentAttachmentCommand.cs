using Fixedfy.Application.Messaging;
using Fixedfy.Application.Persistence;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Storage;
using Fixedfy.Application.Ticketing.Files;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Commands;

/// <summary>
/// Subida de un adjunto a la incidencia (spec 008, US-1; D1–D9): <c>POST
/// /api/v1/incidents/{id}/attachments</c> (multipart <c>file</c>, un fichero por request, D8).
/// El permiso <c>Incident:Comment</c> (D1: el adjunto es parte de la conversación) lo aplica la
/// política de Api como primera barrera y este handler como segunda (AGENTS §14).
/// </summary>
/// <remarks>
/// <para>
/// <b>Orden de guardas OBLIGATORIO</b> (determinista, sin oráculo — el orden de la spec §5:
/// 404 → 403 → 409 → cuota → 413/415 → persistencia):
/// <list type="number">
/// <item><b>Tenant</b>: SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).</item>
/// <item><b>Precondición de transporte</b>: el <see cref="UploadIncidentAttachmentCommand.Content"/>
/// debe ser un stream NO nulo y POSICIONABLE (la Api/T4 memoriza la sección multipart antes de
/// invocar el caso de uso). Sin él no hay tamaño ni validación posibles →
/// <see cref="AttachmentErrors.InvalidContent"/> (400, defensa en profundidad — no filtra
/// existencia del incidente: depende solo de la forma del request).</item>
/// <item><b>404 uniforme</b>: carga tenant-scoped — inexistente ≡ cross-tenant →
/// <see cref="IncidentErrors.NotFound"/> (sin oráculo, US-1). La carga también trae el estado
/// para la guarda D2 sin releer nada.</item>
/// <item><b>403 permiso</b>: <c>Incident:Comment</c> por BD por petición (segunda barrera, D1) →
/// <see cref="AttachmentErrors.UploadForbidden"/>. Un Reporter SÍ puede subir (catálogo 003);
/// un member sin el permiso, no.</item>
/// <item><b>409 D2</b>: si <see cref="Incident.Status"/> es <c>Closed</c> →
/// <see cref="AttachmentErrors.ClosedIncident"/> (código <c>Incident.InvalidTransition</c>).
/// DECISIÓN: se verifica EXPLÍCITAMENTE con el estado ya cargado, ANTES de la cuota y de la
/// validación de contenido, para que el orden 409 → cuota → 413/415 sea determinista sin leer
/// el stream (el guard del Domain es la segunda barrera — misma regla, mismo código; ver
/// <see cref="Incident.AddAttachment"/>).</item>
/// <item><b>Cuota D6</b>: <see cref="IQuotaGuard.AllowAddAttachment"/>(tenant, bytes) con el
/// tamaño MEDIDO del stream posicionable (<see cref="Stream.Length"/> — bytes ya recibidos por
/// el transporte, no un header del cliente; DECISIÓN documentada: es la única fuente
/// disponible en Application antes de persistir y no depende del cliente). Denegada →
/// <see cref="QuotaExceededException"/> (canal existente; Api → 403 <c>QuotaExceeded</c>, sin
/// tocar storage ni repositorio).</item>
/// <item><b>413/415 D3</b>: <see cref="IFileContentValidator.Validate"/> — tamaño ≤ 10 MB,
/// allowlist del declarado y magic bytes fail-closed. El validador rebobina el stream; el
/// content-type CANÓNICO (minúsculas, sin parámetros) es el que se persiste y se pasa al
/// storage.</item>
/// <item><b>Storage</b>: <see cref="IFileStorage.SaveAsync"/>(stream, contentType) →
/// <c>StorageKey</c> opaca del proveedor (D4: jamás derivada del nombre; la ruta física nunca
/// sale del proveedor).</item>
/// <item><b>Domain</b>: <see cref="Incident.AddAttachment"/> — hija SOLO vía raíz (AGENTS §2),
/// con el filename YA SANEADO por <see cref="FileNameSanitizer"/> (D8; el VO revalida la forma
/// RESULTANTE fail-closed → los errores <c>AttachmentFileName.*</c> se PROPAGAN → 400) y el
/// tamaño/clave ya validados. Emite exactamente un <see cref="Fixedfy.Domain.Ticketing.Events.IncidentAttachmentAdded"/>
/// (D9, sin PII).</item>
/// <item><b>Persistencia</b>: commit NORMAL del caso de uso vía <see cref="IUnitOfWork.CommitAsync"/>
/// (spec 016, D2; patrón de assign, 007 — el guard condicional de estado es exclusivo del caso de
/// transición). <b>Auditoría</b>: el pipeline
/// <c>IncidentAuditingBehavior</c> registra <c>IncidentAttachmentAdded</c> con diff
/// <c>{attachment-id, file-name-saneado, size-bytes}</c> — JAMÁS el contenido (§10).</item>
/// </list>
/// </para>
/// <para>
/// Devuelve la entidad hija <see cref="Attachment"/> para que la Api (T4) responda
/// <c>201 Created + Location</c> con el <c>AttachmentId</c>. El
/// <paramref name="ActorId"/> NO viaja en la petición del cliente (AGENTS §15); el STREAM y el
/// length los aporta el transporte (decisión del contrato de T4: multipart memorizado).
/// </para>
/// </remarks>
public sealed record UploadIncidentAttachmentCommand(
    Guid ActorId,
    Guid IncidentId,
    string DeclaredContentType,
    string FileName,
    Stream Content) : ICommand<Result<Attachment>>;

public sealed class UploadIncidentAttachmentCommandValidator : AbstractValidator<UploadIncidentAttachmentCommand>
{
    public UploadIncidentAttachmentCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();

        // Allowlist D3 (forma, case-insensitive): la firma de StoredContentType.Create es la
        // MISMA lista — aquí se anticipa como 400 del pipeline (primera línea) y el validador
        // de contenido la re-verifica como invariante (fail-closed).
        RuleFor(x => x.DeclaredContentType)
            .NotEmpty()
            .Must(declared => declared is not null
                && StoredContentType.AllowedValues.Contains(
                    declared.Trim().ToLowerInvariant(), StringComparer.Ordinal))
            .WithMessage("Declared content type must be one of the allowed types (allowlist D3)");

        // Forma del filename (replica el VO AttachmentFileName para el 400 del endpoint; el
        // saneado de Application es posterior y el VO revalida el RESULTADO como invariante).
        RuleFor(x => x.FileName).NotEmpty();
        RuleFor(x => x.FileName)
            .Must(fileName => fileName is null || fileName.Trim().Length <= AttachmentFileName.MaxLength)
            .WithMessage($"File name cannot exceed {AttachmentFileName.MaxLength} characters");

        // El transporte SIEMPRE aporta el stream (memoria de la sección multipart); nulo es
        // forma. Que sea posicionable lo verifica el handler (precondición de transporte).
        RuleFor(x => x.Content).NotNull();
    }
}

public sealed class UploadIncidentAttachmentCommandHandler(
    IIncidentRepository incidents,
    ITenantPermissionReader permissions,
    ITenantContext tenantContext,
    IQuotaGuard quotaGuard,
    IFileContentValidator contentValidator,
    IFileStorage fileStorage,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<UploadIncidentAttachmentCommand, Result<Attachment>>
{
    public async Task<Result<Attachment>> Handle(UploadIncidentAttachmentCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<Attachment>(IncidentErrors.NoTenantContext);
        }

        // Precondición de transporte: stream posicionable (la Api memoriza el multipart).
        // Fail-closed: sin él no hay tamaño medible ni muestra posible (no se adivina).
        if (request.Content is null || !request.Content.CanSeek)
        {
            return Result.Failure<Attachment>(AttachmentErrors.InvalidContent);
        }

        var organizationId = OrganizationId.From(tenantId);
        var actorId = ActorId.From(request.ActorId);

        // Guarda 1 — 404 uniforme (inexistente ≡ cross-tenant, sin oráculo). La carga trae el
        // estado para la guarda D2 (el incidente ya está en memoria: consulta ligera, cero
        // relecturas).
        var incident = await incidents.GetAsync(
            IncidentId.From(request.IncidentId), organizationId, cancellationToken);
        if (incident is null)
        {
            return Result.Failure<Attachment>(IncidentErrors.NotFound);
        }

        // Guarda 2 — permiso Incident:Comment por BD por petición (D1; segunda barrera → 403).
        if (!await permissions.HasPermissionAsync(
                request.ActorId, tenantId, IncidentPermissions.Comment, cancellationToken))
        {
            return Result.Failure<Attachment>(AttachmentErrors.UploadForbidden);
        }

        // Guarda 3 — 409 D2 (ANTES de cuota y de 413/415, orden de la spec): el estado ya está
        // cargado. El guard de Domain es la segunda barrera con el MISMO código.
        if (incident.Status == IncidentStatus.Closed)
        {
            return Result.Failure<Attachment>(AttachmentErrors.ClosedIncident);
        }

        // Guarda 4 — cuota D6 con el tamaño MEDIDO del stream (bytes reales recibidos; ANTES de
        // persistir y ANTES de la validación de contenido, orden de la spec). Denegada →
        // excepción de cuota del puerto (Api → 403 QuotaExceeded, mapeo existente).
        var sizeBytes = request.Content.Length;
        if (!quotaGuard.AllowAddAttachment(tenantId, sizeBytes))
        {
            throw new QuotaExceededException(tenantId, "MaxStorageBytes");
        }

        // Guarda 5 — D3: tamaño ≤ 10 MB, allowlist + magic bytes fail-closed. El validador
        // rebobina el stream y devuelve el tipo CANÓNICO que se persiste.
        var validation = contentValidator.Validate(request.Content, request.DeclaredContentType);
        if (validation.IsFailure)
        {
            return Result.Failure<Attachment>(validation.Error!.Value);
        }

        // Saneado del filename ANTES del Domain (D8) y pre-validación de la forma RESULTANTE:
        // si el nombre queda vacío o inválido, se PROPAGA el error del VO ANTES de persistir
        // contenido (sin huérfanos en el storage); Domain lo revalida como invariante.
        var sanitizedFileName = FileNameSanitizer.Sanitize(request.FileName);
        var fileNameResult = AttachmentFileName.Create(sanitizedFileName);
        if (fileNameResult.IsFailure)
        {
            return Result.Failure<Attachment>(fileNameResult.Error);
        }

        // Persistencia del contenido: clave opaca del proveedor (D4). Solo después de pasar
        // TODAS las guardas se toca el storage (nada persistido ante 404/403/409/403-cuota/413/415).
        var storageKey = await fileStorage.SaveAsync(
            request.Content, validation.ContentType!.Value, cancellationToken);

        // Domain — hija SOLO vía raíz (AGENTS §2). Emite exactamente un
        // IncidentAttachmentAdded (D9, sin PII).
        var attachmentResult = incident.AddAttachment(
            storageKey, sanitizedFileName, validation.ContentType!.Value, validation.SizeBytes, actorId, clock);
        if (attachmentResult.IsFailure)
        {
            return Result.Failure<Attachment>(attachmentResult.Error);
        }

        // Commit único del caso de uso (spec 016, D2) y publicación del evento D9 tras el commit.
        await unitOfWork.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(incident, cancellationToken);

        return Result.Success(attachmentResult.Value);
    }

    private async Task PublishDomainEventsAsync(Incident incident, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in incident.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        incident.ClearDomainEvents();
    }
}
