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

namespace Fixedfy.Application.Ticketing.Commands;

/// <summary>
/// Creación de una prioridad de taxonomía por el TenantAdmin (spec 005, US-3):
/// <c>POST /api/v1/priorities</c>. Análoga a <see cref="CreateCategoryCommand"/> con
/// <c>sort-order</c> (1..100, base del orden de presentación; el límite lo valida el VO
/// <c>SortOrder</c> en Domain y la forma aquí). Devuelve la raíz creada; la Api responde
/// <c>201 Created + Location</c>.
/// </summary>
/// <remarks>
/// El <paramref name="TenantId"/> SIEMPRE de <see cref="ITenantContext"/> (AGENTS §15).
/// Reglas: límite ≤200 por tipo con conteo en la misma transacción que el insert; unicidad
/// optimista por <c>NameKey</c> (árbitro final: índice único →
/// <see cref="PriorityNameConflictException"/>); creación vía raíz
/// <see cref="Priority.Create"/>; commit único.
/// </remarks>
public sealed record CreatePriorityCommand(
    Guid ActorId,
    string Name,
    int SortOrder) : ICommand<Result<Priority>>;

public sealed class CreatePriorityCommandValidator : AbstractValidator<CreatePriorityCommand>
{
    public CreatePriorityCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(TaxonomyName.MaxLength);

        // Forma del orden (invariante 1..100 también en el VO de Domain, regla 4).
        RuleFor(x => x.SortOrder)
            .InclusiveBetween(SortOrder.MinValue, SortOrder.MaxValue);
    }
}

public sealed class CreatePriorityCommandHandler(
    IPriorityRepository priorities,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<CreatePriorityCommand, Result<Priority>>
{
    public async Task<Result<Priority>> Handle(CreatePriorityCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<Priority>(TaxonomyErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        var nameResult = TaxonomyName.Create(request.Name);
        if (nameResult.IsFailure)
        {
            return Result.Failure<Priority>(nameResult.Error);
        }

        // Límite (regla 3): conteo RESULTANTE leído en la misma transacción que el insert.
        var count = await priorities.CountAsync(organizationId, cancellationToken);
        var limitResult = TaxonomyRules.EnsureWithinLimit(count + 1);
        if (limitResult.IsFailure)
        {
            return Result.Failure<Priority>(limitResult.Error);
        }

        // Unicidad optimista (regla 2); árbitro final: índice único de BD.
        var existing = await priorities.GetByNameKeyAsync(
            organizationId, nameResult.Value.NameKey, cancellationToken);
        if (existing is not null)
        {
            return Result.Failure<Priority>(TaxonomyErrors.PriorityDuplicateName);
        }

        // Creación vía raíz (valida también el SortOrder 1..100; emite PriorityCreated).
        var createResult = Priority.Create(organizationId, nameResult.Value.Value, request.SortOrder, clock);
        if (createResult.IsFailure)
        {
            return Result.Failure<Priority>(createResult.Error);
        }

        var priority = createResult.Value;

        await priorities.AddAsync(priority, cancellationToken);
        // Commit único del caso de uso (spec 016, D2).
        await unitOfWork.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(priority, cancellationToken);

        return Result.Success(priority);
    }

    private async Task PublishDomainEventsAsync(Priority priority, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in priority.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        priority.ClearDomainEvents();
    }
}
