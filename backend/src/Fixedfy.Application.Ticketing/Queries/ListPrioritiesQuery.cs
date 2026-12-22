using Fixedfy.Application.Messaging;
using Fixedfy.Application.Persistence;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Listado COMPLETO de prioridades del tenant (spec 005, US-2): <c>GET /api/v1/priorities</c>.
/// Incluye activas e inactivas. Sin paginación (regla de dominio 3). Orden de presentación:
/// <c>SortOrder</c> y, en empates, <c>NameKey</c> (ordinal; determinista en dual-BD).
/// </summary>
/// <remarks>
/// <b>Semilla perezosa D3 (US-1)</b>: independiente de la de categorías — un tenant con
/// categorías pero SIN prioridades siembra aquí las 4 prioridades de D5. Mismo contrato
/// todo-o-nada, misma idempotencia ante carrera por índice único
/// (<see cref="CategoryNameConflictException"/> análogo:
/// <see cref="PriorityNameConflictException"/>). El <paramref name="TenantId"/> SIEMPRE de
/// <see cref="ITenantContext"/> (AGENTS §15); <paramref name="ActorId"/> solo alimenta la
/// auditoría de la semilla.
/// </remarks>
public sealed record ListPrioritiesQuery(Guid ActorId) : IQuery<Result<PriorityList>>;

/// <summary>
/// Resultado de la query. <see cref="SeededNames"/> solo contiene los nombres sembrados POR
/// ESTA petición (vacío en los demás casos): lo consume el behavior de auditoría para la
/// entrada <c>TaxonomySeeded</c>.
/// </summary>
public sealed record PriorityList(IReadOnlyList<Priority> Items, IReadOnlyList<string> SeededNames);

public sealed class ListPrioritiesQueryValidator : AbstractValidator<ListPrioritiesQuery>
{
    public ListPrioritiesQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
    }
}

public sealed class ListPrioritiesQueryHandler(
    IPriorityRepository priorities,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<ListPrioritiesQuery, Result<PriorityList>>
{
    public async Task<Result<PriorityList>> Handle(ListPrioritiesQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<PriorityList>(TaxonomyErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        var entries = await priorities.ListAsync(organizationId, cancellationToken);

        IReadOnlyList<string> seededNames = [];
        if (entries.Count == 0)
        {
            var seedResult = await SeedDefaultsAsync(organizationId, cancellationToken);
            if (seedResult is { IsSuccess: true } success)
            {
                // Relectura tras la escritura (US-1: la respuesta YA contiene los defaults).
                // En la carrera perdida success.Value es vacío (no audita esta petición).
                entries = await priorities.ListAsync(organizationId, cancellationToken);
                seededNames = success.Value;
            }
            else
            {
                return Result.Failure<PriorityList>(seedResult.Error);
            }
        }

        return Result.Success(new PriorityList(Order(entries), seededNames));
    }

    private async Task<Result<IReadOnlyList<string>>> SeedDefaultsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken)
    {
        var seeded = new List<Priority>(TaxonomyDefaults.Priorities.Count);
        foreach (var definition in TaxonomyDefaults.Priorities)
        {
            var createResult = Priority.Create(organizationId, definition.Name, definition.SortOrder, clock);
            if (createResult.IsFailure)
            {
                return Result.Failure<IReadOnlyList<string>>(createResult.Error);
            }

            seeded.Add(createResult.Value);
        }

        await priorities.AddRangeAsync(seeded, cancellationToken);

        try
        {
            // Commit único del caso de uso (spec 016, D2).
            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch (PriorityNameConflictException)
        {
            // Carrera US-1: otra petición sembró primero; el índice único absorbió el INSERT y
            // el SaveChanges fallido no persistió nada de ESTA petición. Idempotente.
            return Result.Success<IReadOnlyList<string>>([]);
        }

        await PublishDomainEventsAsync(seeded, cancellationToken);

        return Result.Success<IReadOnlyList<string>>(seeded.Select(priority => priority.Name.Value).ToArray());
    }

    private async Task PublishDomainEventsAsync(IReadOnlyList<Priority> seeded, CancellationToken cancellationToken)
    {
        foreach (var priority in seeded)
        {
            foreach (var domainEvent in priority.DomainEvents.ToArray())
            {
                await publisher.Publish(domainEvent, cancellationToken);
            }

            priority.ClearDomainEvents();
        }
    }

    /// <summary>Orden de presentación US-2: <c>SortOrder</c> y, en empates, <c>NameKey</c> ordinal.</summary>
    private static IReadOnlyList<Priority> Order(IReadOnlyList<Priority> entries) =>
        entries
            .OrderBy(priority => priority.SortOrder.Value)
            .ThenBy(priority => priority.NameKey, StringComparer.Ordinal)
            .ToArray();
}
