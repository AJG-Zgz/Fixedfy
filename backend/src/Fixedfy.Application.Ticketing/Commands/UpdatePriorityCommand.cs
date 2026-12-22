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
/// Edición PARCIAL de una prioridad (spec 005, US-4): <c>PATCH /api/v1/priorities/{id}</c>.
/// Mismo contrato que <see cref="UpdateCategoryCommand"/> con <c>sort-order</c> (1..100) en
/// lugar de descripción; <see cref="TaxonomyErrors.PriorityNotFound"/> uniforme (sin oráculo
/// cross-tenant); renombrado revalida unicidad excluyéndose a sí mismo; mutaciones vía raíz;
/// sin borrado físico (D2).
/// </summary>
/// <remarks>
/// El <paramref name="TenantId"/> SIEMPRE de <see cref="ITenantContext"/> (AGENTS §15).
/// Semántica de campos con binding JSON: <c>null</c> = "no presente"; <c>sort-order</c> es
/// obligatorio cuando el cuerpo lo trae (no hay "vaciar" un orden: siempre hay un valor
/// 1..100). <c>Previous*</c> solo alimenta el diff de auditoría.
/// </remarks>
public sealed record UpdatePriorityCommand(
    Guid ActorId,
    Guid PriorityId,
    string? Name = null,
    int? SortOrder = null,
    bool? IsActive = null) : ICommand<Result<UpdatedPriority>>;

/// <summary>
/// Estado resultante del PATCH: la raíz actualizada + los valores ANTERIORES de los campos
/// presentes en la petición (solo para el diff de auditoría).
/// </summary>
public sealed record UpdatedPriority(
    Priority Priority,
    string? PreviousName,
    int? PreviousSortOrder,
    bool? PreviousIsActive);

public sealed class UpdatePriorityCommandValidator : AbstractValidator<UpdatePriorityCommand>
{
    public UpdatePriorityCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.PriorityId).NotEmpty();

        // US-4: cuerpo vacío o sin campos aplicables ⇒ 400 (validación de forma).
        RuleFor(x => x)
            .Must(request => request.Name is not null
                || request.SortOrder is not null
                || request.IsActive is not null)
            .WithMessage("At least one of 'name', 'sort-order' or 'is-active' is required");

        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(TaxonomyName.MaxLength)
            .When(x => x.Name is not null);

        // Forma del orden presente (invariante 1..100 también en el VO de Domain, regla 4).
        RuleFor(x => x.SortOrder)
            .InclusiveBetween(SortOrder.MinValue, SortOrder.MaxValue)
            .When(x => x.SortOrder is not null);
    }
}

public sealed class UpdatePriorityCommandHandler(
    IPriorityRepository priorities,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<UpdatePriorityCommand, Result<UpdatedPriority>>
{
    public async Task<Result<UpdatedPriority>> Handle(UpdatePriorityCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<UpdatedPriority>(TaxonomyErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        // Lookup SIEMPRE dentro del tenant: inexistente y cross-tenant ⇒ el MISMO 404 (US-4).
        var priority = await priorities.GetAsync(
            PriorityId.From(request.PriorityId), organizationId, cancellationToken);
        if (priority is null)
        {
            return Result.Failure<UpdatedPriority>(TaxonomyErrors.PriorityNotFound);
        }

        var previousName = priority.Name.Value;
        var previousSortOrder = priority.SortOrder.Value;
        var previousIsActive = priority.IsActive;

        // Solo campos presentes (PATCH parcial); cada mutación pasa por la raíz.
        if (request.Name is not null)
        {
            var renameResult = priority.Rename(request.Name, clock);
            if (renameResult.IsFailure)
            {
                return Result.Failure<UpdatedPriority>(renameResult.Error);
            }
        }

        if (request.SortOrder is not null)
        {
            var sortOrderResult = priority.SetSortOrder(request.SortOrder.Value, clock);
            if (sortOrderResult.IsFailure)
            {
                return Result.Failure<UpdatedPriority>(sortOrderResult.Error);
            }
        }

        if (request.IsActive is not null)
        {
            // Ambas idempotentes en la raíz (no-op sin evento ni UpdatedAt si ya está así).
            var statusResult = request.IsActive.Value
                ? priority.Reactivate(clock)
                : priority.Deactivate(clock);
            if (statusResult.IsFailure)
            {
                return Result.Failure<UpdatedPriority>(statusResult.Error);
            }
        }

        // Renombrado ⇒ revalidar unicidad EXCLUYÉNDOSE a sí mismo (regla 2).
        if (request.Name is not null)
        {
            var other = await priorities.GetByNameKeyAsync(
                organizationId, priority.NameKey, cancellationToken);
            if (other is not null && !other.Id.Equals(priority.Id))
            {
                return Result.Failure<UpdatedPriority>(TaxonomyErrors.PriorityDuplicateName);
            }
        }

        // Commit único del caso de uso (spec 016, D2).
        await unitOfWork.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(priority, cancellationToken);

        return Result.Success(new UpdatedPriority(
            priority,
            request.Name is not null ? previousName : null,
            request.SortOrder is not null ? previousSortOrder : null,
            request.IsActive is not null ? previousIsActive : null));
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
