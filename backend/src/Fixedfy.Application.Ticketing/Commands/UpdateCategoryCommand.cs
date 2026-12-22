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
/// Edición PARCIAL de una categoría (spec 005, US-4): <c>PATCH /api/v1/categories/{id}</c>.
/// Solo se aplican los campos presentes en el cuerpo; un cuerpo sin NINGÚN campo aplicable es
/// error de validación (400 en Api). Mutaciones EXCLUSIVAMENTE vía métodos de la raíz
/// (<see cref="Category.Rename"/>/<see cref="Category.SetDescription"/>,
/// <see cref="Category.Reactivate"/>/<see cref="Category.Deactivate"/> — sin borrado físico, D2;
/// renombrar una inactiva está permitido, regla 1). El renombrado recalcula <c>NameKey</c> y
/// revalida la unicidad EXCLUYÉNDOSE a sí mismo (regla 2; árbitro final: índice único).
/// </summary>
/// <remarks>
/// <para>
/// <b>NotFound uniforme (US-4, sin oráculo)</b>: id inexistente y de otro tenant devuelven el
/// MISMO <see cref="TaxonomyErrors.CategoryNotFound"/> — el repo filtra por organización y
/// devolvería <c>null</c> en ambos casos.
/// </para>
/// <para>
/// Semántica de campos con binding JSON: un campo <c>null</c> (o ausente) significa "no
/// presente" — la Api no distingue ausencia de <c>null</c> explícito. Para LIMPIAR la
/// descripción se envía <c>""</c> (el VO la normaliza a "sin descripción"; el handler la
/// trata como presente → llama a <c>SetDescription</c>). Los valores
/// <c>Previous*</c> del resultado SOLO alimentan el diff de auditoría (patrón
/// <c>ManagedUser</c> de 003); la Api los excluye del cuerpo del contrato.
/// </para>
/// </remarks>
public sealed record UpdateCategoryCommand(
    Guid ActorId,
    Guid CategoryId,
    string? Name = null,
    string? Description = null,
    bool? IsActive = null) : ICommand<Result<UpdatedCategory>>;

/// <summary>
/// Estado resultante del PATCH: la raíz actualizada + los valores ANTERIORES de los campos
/// presentes en la petición (solo para el diff de auditoría).
/// </summary>
public sealed record UpdatedCategory(
    Category Category,
    string? PreviousName,
    string? PreviousDescription,
    bool? PreviousIsActive);

public sealed class UpdateCategoryCommandValidator : AbstractValidator<UpdateCategoryCommand>
{
    public UpdateCategoryCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.CategoryId).NotEmpty();

        // US-4: cuerpo vacío o sin campos aplicables ⇒ 400 (validación de forma).
        RuleFor(x => x)
            .Must(request => request.Name is not null
                || request.Description is not null
                || request.IsActive is not null)
            .WithMessage("At least one of 'name', 'description' or 'is-active' is required");

        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(TaxonomyName.MaxLength)
            .When(x => x.Name is not null);

        // "" (limpiar) es válido; solo se acota la longitud de lo presente.
        RuleFor(x => x.Description)
            .MaximumLength(TaxonomyDescription.MaxLength)
            .When(x => x.Description is not null);
    }
}

public sealed class UpdateCategoryCommandHandler(
    ICategoryRepository categories,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<UpdateCategoryCommand, Result<UpdatedCategory>>
{
    public async Task<Result<UpdatedCategory>> Handle(UpdateCategoryCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<UpdatedCategory>(TaxonomyErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        // Lookup SIEMPRE dentro del tenant: inexistente y cross-tenant ⇒ el MISMO 404 (US-4).
        var category = await categories.GetAsync(
            CategoryId.From(request.CategoryId), organizationId, cancellationToken);
        if (category is null)
        {
            return Result.Failure<UpdatedCategory>(TaxonomyErrors.CategoryNotFound);
        }

        var previousName = category.Name.Value;
        var previousDescription = category.Description?.Value;
        var previousIsActive = category.IsActive;

        // Solo campos presentes (PATCH parcial); cada mutación pasa por la raíz.
        if (request.Name is not null)
        {
            var renameResult = category.Rename(request.Name, clock);
            if (renameResult.IsFailure)
            {
                return Result.Failure<UpdatedCategory>(renameResult.Error);
            }
        }

        if (request.Description is not null)
        {
            // "" limpia la descripción (VO: vacío ⇒ null), decisión D2.
            var descriptionResult = category.SetDescription(request.Description, clock);
            if (descriptionResult.IsFailure)
            {
                return Result.Failure<UpdatedCategory>(descriptionResult.Error);
            }
        }

        if (request.IsActive is not null)
        {
            // Ambas son idempotentes en la raíz (no-op sin evento ni UpdatedAt si ya está así).
            var statusResult = request.IsActive.Value
                ? category.Reactivate(clock)
                : category.Deactivate(clock);
            if (statusResult.IsFailure)
            {
                return Result.Failure<UpdatedCategory>(statusResult.Error);
            }
        }

        // Renombrado ⇒ revalidar unicidad EXCLUYÉNDOSE a sí mismo (regla 2). El árbitro final
        // ante carreras sigue siendo el índice único (→ CategoryNameConflictException, que la
        // Api mapea a 409 igual que la precomprobación).
        if (request.Name is not null)
        {
            var other = await categories.GetByNameKeyAsync(
                organizationId, category.NameKey, cancellationToken);
            if (other is not null && !other.Id.Equals(category.Id))
            {
                return Result.Failure<UpdatedCategory>(TaxonomyErrors.CategoryDuplicateName);
            }
        }

        // Commit único del caso de uso (spec 016, D2).
        await unitOfWork.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(category, cancellationToken);

        return Result.Success(new UpdatedCategory(
            category,
            request.Name is not null ? previousName : null,
            request.Description is not null ? previousDescription : null,
            request.IsActive is not null ? previousIsActive : null));
    }

    private async Task PublishDomainEventsAsync(Category category, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in category.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        category.ClearDomainEvents();
    }
}
