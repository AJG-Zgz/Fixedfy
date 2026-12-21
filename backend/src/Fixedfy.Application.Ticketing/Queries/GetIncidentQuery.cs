using Fixedfy.Application.Messaging;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Detalle read-only de una incidencia del tenant (specs 006 US-3, 007 US-3/US-4 y 008 US-3): <c>GET
/// /api/v1/incidents/{id}</c>. Cuerpo completo (incluida la descripción Markdown cruda — el
/// render seguro es de presentación, D2) con el mismo enriquecimiento que la lista (D6/D8), el
/// ciclo de vida: <c>assigned-to/assigned-at</c>, conversación
/// (<see cref="IncidentDetail.Comments"/>) y timeline (D4, proyección del AuditLog vía
/// <see cref="IIncidentTimelineReader"/>) y, NUEVO en 008, los adjuntos
/// (<see cref="IncidentDetail.Attachments"/> — metadatos DESC por creación con email del
/// uploader, D8).
/// </summary>
/// <remarks>
/// <para>
/// <b>D9 en lectura (sin oráculo)</b>: el permiso <c>Incident:CommentInternal</c> del caller
/// (resuelto por BD por petición con <see cref="ITenantPermissionReader"/>) decide, en UN solo
/// punto, si los comentarios internos aparecen (filtrado en Application) y si el timeline se lee
/// con <c>includeInternal</c> (filtrado por el reader). Un caller sin permiso jamás recibe
/// indicios de su existencia (US-4: el cuerpo es el mismo que vería "no existe").
/// </para>
/// <para>
/// <b>404 uniforme (US-3, sin oráculo)</b>: id inexistente y de OTRO tenant devuelven el MISMO
/// error <see cref="IncidentErrors.NotFound"/> — <see cref="IIncidentRepository.GetAsync"/> es
/// ciego a filas cross-tenant.
/// </para>
/// <para>
/// El <paramref name="TenantId"/> NO viaja en la petición: el handler lo toma SIEMPRE de
/// <see cref="ITenantContext"/> (AGENTS §15); el id del incidente viene de la ruta y NUNCA
/// autoriza por sí solo.
/// </para>
/// <para>
/// <b>Contrato para T3</b>: <c>EfIncidentRepository.GetAsync</c> debe cargar las colecciones de
/// comentarios Y ADJUNTOS del agregado (hijas vía raíz — 008 §3); el email del ASIGNADO, del
/// autor de cada comentario y del UPLOADER de cada adjunto (US-3 de 008) lo resuelve
/// <c>EfIncidentReadEnricher</c> ampliando el lote de ids de usuario.
/// </para>
/// </remarks>
public sealed record GetIncidentQuery(Guid ActorId, Guid IncidentId) : IQuery<Result<IncidentDetail>>;

public sealed class GetIncidentQueryValidator : AbstractValidator<GetIncidentQuery>
{
    public GetIncidentQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();
    }
}

public sealed class GetIncidentQueryHandler(
    IIncidentRepository incidents,
    IIncidentReadEnricher enricher,
    ITenantPermissionReader permissions,
    IIncidentTimelineReader timeline,
    ITenantContext tenantContext) : IRequestHandler<GetIncidentQuery, Result<IncidentDetail>>
{
    public async Task<Result<IncidentDetail>> Handle(GetIncidentQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<IncidentDetail>(IncidentErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        // null ⇔ inexistente O de otro tenant: 404 uniforme sin oráculo (US-3).
        var incident = await incidents.GetAsync(
            IncidentId.From(request.IncidentId), organizationId, cancellationToken);
        if (incident is null)
        {
            return Result.Failure<IncidentDetail>(IncidentErrors.NotFound);
        }

        // D9 en lectura: UNA decisión de permiso alimenta el filtrado de comentarios (Application)
        // y el flag del reader (Infrastructure). Solo lectura: sin auditoría (§9).
        var canViewInternal = await permissions.HasPermissionAsync(
            request.ActorId, tenantId, IncidentPermissions.CommentInternal, cancellationToken);

        var entries = await timeline.GetTimelineAsync(
            tenantId, request.IncidentId, canViewInternal, cancellationToken);

        var enrichment = await enricher.EnrichAsync(
            organizationId, [incident], cancellationToken);

        return Result.Success(IncidentDetail.From(incident, enrichment, canViewInternal, entries));
    }
}
