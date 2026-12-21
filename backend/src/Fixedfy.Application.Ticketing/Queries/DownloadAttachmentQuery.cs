using Fixedfy.Application.Messaging;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Descarga de un adjunto por el par (incidente, attachmentId) — spec 008, US-2/D5 con la
/// <b>ENMIENDA 1 RATIFICADA (2026-12-21)</b>: la ruta es
/// <c>GET /api/v1/incidents/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c> y el
/// <c>storageKey</c> JAMÁS sale del backend (el cliente solo conoce el <c>attachmentId</c>, que
/// recibe en el 201 de subida y en el listado del detalle). La query localiza el INCIDENTE
/// TENANT-SCOPED (patrón de <see cref="GetIncidentQuery"/>: <c>IIncidentRepository.GetAsync</c>,
/// ciego a filas cross-tenant) y autoriza al caller con <c>Incident:View</c> (por BD por
/// petición); el adjunto se busca DENTRO de <c>incident.Attachments</c> (hijas vía raíz) por id.
/// </summary>
/// <remarks>
/// <para>
/// <b>404 uniforme (sin oráculo, US-2)</b>: incidente inexistente, de OTRO tenant, attachmentId
/// inexistente o ajeno a ESA incidencia, y caller sin <c>Incident:View</c> devuelven el MISMO
/// <see cref="IncidentErrors.NotFound"/>. La pertenencia de la hija a la raíz la fija el propio
/// agregado (la entidad hija no porta el enlace: lo estampa Infrastructure al guardar), así que
/// «attachmentId de otra incidencia del MISMO tenant» es exactamente «no encontrada en esta
/// raíz» — el mismo 404, sin filtrar existencias.
/// </para>
/// <para>
/// <b>El resultado lleva la clave opaca de storage como dato INTERNO de Api</b>
/// (<see cref="AttachmentDownload.StorageKey"/>): la Api (T4) la necesita para
/// <c>IFileStorage.OpenReadAsync</c> tras el lookup autorizado — JAMÁS se serializa ni viaja en
/// cabeceras (D4). La Api no recibe nunca una clave que no haya pasado por el lookup
/// tenant-scoped + permiso de ESTA query.
/// </para>
/// <para>
/// <b>Sin auditoría</b>: lectura (§10 — mantener consistencia con 005/007). El
/// <paramref name="ActorId"/> lo resuelve la Api desde el token; el tenant, SIEMPRE del
/// contexto autenticado (jamás de la petición, AGENTS §15).
/// </para>
/// </remarks>
public sealed record DownloadAttachmentQuery(Guid ActorId, Guid IncidentId, Guid AttachmentId) : IQuery<Result<AttachmentDownload>>;

public sealed class DownloadAttachmentQueryValidator : AbstractValidator<DownloadAttachmentQuery>
{
    public DownloadAttachmentQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.AttachmentId).NotEmpty();
    }
}

public sealed class DownloadAttachmentQueryHandler(
    IIncidentRepository incidents,
    ITenantPermissionReader permissions,
    ITenantContext tenantContext) : IRequestHandler<DownloadAttachmentQuery, Result<AttachmentDownload>>
{
    public async Task<Result<AttachmentDownload>> Handle(DownloadAttachmentQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        // null ⇔ inexistente O de otro tenant: 404 uniforme sin oráculo (US-2/D5). La carga
        // trae la raíz CON sus adjuntos (contrato T3: GetAsync hidrata la colección privada).
        var incident = await incidents.GetAsync(
            IncidentId.From(request.IncidentId), organizationId, cancellationToken);
        if (incident is null)
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NotFound);
        }

        // Permiso Incident:View del caller (por BD por petición). Sin permiso → el MISMO 404
        // (inexistente ≡ ajeno ≡ sin permiso — sin oráculo de existencia ni de permiso).
        if (!await permissions.HasPermissionAsync(
                request.ActorId, tenantId, IncidentPermissions.View, cancellationToken))
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NotFound);
        }

        // La hija se busca DENTRO de la raíz: un attachmentId de OTRA incidencia del MISMO
        // tenant no está en esta colección → el MISMO 404 (la pertenencia la fija el agregado).
        var attachment = incident.Attachments
            .FirstOrDefault(candidate => candidate.Id.Value == request.AttachmentId);
        if (attachment is null)
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NotFound);
        }

        return Result.Success(new AttachmentDownload(
            attachment.Id.Value,
            incident.Id.Value,
            attachment.FileName.Value,
            attachment.ContentType.Value,
            attachment.SizeBytes,
            attachment.StorageKey.Value));
    }
}
