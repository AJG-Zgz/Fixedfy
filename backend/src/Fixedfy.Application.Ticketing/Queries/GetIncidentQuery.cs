using Fixedfy.Application.Messaging;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Detalle read-only de una incidencia del tenant (spec 006, US-3, D7): <c>GET
/// /api/v1/incidents/{id}</c>. Cuerpo completo (incluida la descripción Markdown cruda — el
/// render seguro es de presentación, D2) con el mismo enriquecimiento que la lista (D6/D8).
/// </summary>
/// <remarks>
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

        var enrichment = await enricher.EnrichAsync(
            organizationId, [incident], cancellationToken);

        return Result.Success(IncidentDetail.From(incident, enrichment));
    }
}
