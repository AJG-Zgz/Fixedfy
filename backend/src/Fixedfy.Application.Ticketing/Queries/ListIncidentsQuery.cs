using Fixedfy.Application.Messaging;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Listado paginado del board compartido del tenant (spec 006, US-2, D3): <c>GET
/// /api/v1/incidents?page&amp;pageSize</c>. Todos los members activos ven TODAS las incidencias
/// del tenant (D3; el refinamiento por rol no existe en 006). Orden de presentación:
/// <c>CreatedAt</c> DESC (más nuevas primero), con desempate determinista por
/// <c>Reference</c> DESC (ordinal, independiente de collations del motor — dual-BD).
/// </summary>
/// <remarks>
/// <para>
/// Los <paramref name="Page"/>/<paramref name="PageSize"/> viajan con los defaults del contrato
/// (1/20) y la Api los rellena desde la query string kebab-case; el validador aplica los límites
/// US-2 (página ≥1, pageSize 1..100) → 400 antes de llegar al handler.
/// </para>
/// <para>
/// El <paramref name="TenantId"/> NO viaja en la petición: el handler lo toma SIEMPRE de
/// <see cref="ITenantContext"/> (AGENTS §15). El total para <c>X-Total-Count</c> sale de
/// <see cref="IIncidentRepository.CountAsync"/> sobre el MISMO tenant.
/// </para>
/// </remarks>
public sealed record ListIncidentsQuery(Guid ActorId, int Page = 1, int PageSize = 20) : IQuery<Result<IncidentPage>>;

public sealed class ListIncidentsQueryValidator : AbstractValidator<ListIncidentsQuery>
{
    public ListIncidentsQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        // Límites US-2: página ≥1, pageSize 1..100 (defaults 1/20 ya en el record).
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListIncidentsQueryHandler(
    IIncidentRepository incidents,
    IIncidentReadEnricher enricher,
    ITenantContext tenantContext) : IRequestHandler<ListIncidentsQuery, Result<IncidentPage>>
{
    public async Task<Result<IncidentPage>> Handle(ListIncidentsQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<IncidentPage>(IncidentErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        var rows = await incidents.ListPagedAsync(organizationId, request.Page, request.PageSize, cancellationToken);
        var total = await incidents.CountAsync(organizationId, cancellationToken);

        // Orden de presentación US-2 (el repo no promete orden): CreatedAt DESC, desempate
        // Reference DESC — determinista, sin collations del motor (dual-BD).
        var ordered = rows
            .OrderByDescending(incident => incident.CreatedAt)
            .ThenByDescending(incident => incident.Reference.Value, StringComparer.Ordinal)
            .ToArray();

        // Enriquecimiento por join en Infrastructure (D6/D8): nombres de taxonomía + email.
        var enrichment = await enricher.EnrichAsync(organizationId, ordered, cancellationToken);

        var items = ordered
            .Select(incident => IncidentListItem.From(incident, enrichment))
            .ToArray();

        return Result.Success(new IncidentPage(items, request.Page, request.PageSize, total));
    }
}
