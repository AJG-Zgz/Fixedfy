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
/// Creación de una categoría de taxonomía por el TenantAdmin (spec 005, US-3):
/// <c>POST /api/v1/categories</c>. El permiso <c>Tenant:Configure</c> lo aplica la política de
/// la Api (patrón de 003, autorización por membership en BD por petición) — el handler no puede
/// re-verificarlo porque el contexto Ticketing NO referencia a Identity (spec §3). Devuelve la
/// raíz creada; la Api responde <c>201 Created + Location</c> con el cuerpo kebab-case.
/// </summary>
/// <remarks>
/// <para>
/// El <paramref name="TenantId"/> NO viaja en la petición: el handler lo toma SIEMPRE de
/// <see cref="ITenantContext"/> (derivado del JWT, AGENTS §15). <paramref name="ActorId"/> lo
/// aporta la Api desde el token y solo alimenta la auditoría.
/// </para>
/// <para>
/// Reglas aplicadas (en orden): límite ≤200 por tipo y tenant
/// (<see cref="TaxonomyRules.EnsureWithinLimit"/> sobre el conteo RESULTANTE, leído en la misma
/// transacción que el insert — contrato de <see cref="ICategoryRepository"/>); unicidad
/// optimista por <c>NameKey</c> vía <see cref="ICategoryRepository.GetByNameKeyAsync"/>
/// (árbitro final ante carreras: índice único, que la implementación traduce a
/// <see cref="CategoryNameConflictException"/>); creación vía raíz
/// <see cref="Category.Create"/> (invariantes de forma en Domain). El commit es único del caso
/// de uso vía <see cref="IUnitOfWork.CommitAsync"/> (spec 016, D2).
/// </para>
/// </remarks>
public sealed record CreateCategoryCommand(
    Guid ActorId,
    string Name,
    string? Description) : ICommand<Result<Category>>;

public sealed class CreateCategoryCommandValidator : AbstractValidator<CreateCategoryCommand>
{
    public CreateCategoryCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        // Forma del nombre (las invariantes finas las re-valida el VO en Domain).
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(TaxonomyName.MaxLength);

        // Forma de la descripción opcional (vacía ⇒ "sin descripción", decisión D2).
        RuleFor(x => x.Description)
            .MaximumLength(TaxonomyDescription.MaxLength);
    }
}

public sealed class CreateCategoryCommandHandler(
    ICategoryRepository categories,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<CreateCategoryCommand, Result<Category>>
{
    public async Task<Result<Category>> Handle(CreateCategoryCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<Category>(TaxonomyErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        // Forma del nombre a través del VO (fuente única de la normalización NameKey).
        var nameResult = TaxonomyName.Create(request.Name);
        if (nameResult.IsFailure)
        {
            return Result.Failure<Category>(nameResult.Error);
        }

        // Límite (regla 3): conteo RESULTANTE (la entrada nº 201 es la que falla, US-3).
        // El conteo se lee en la MISMA transacción que el insert (contrato del repo).
        var count = await categories.CountAsync(organizationId, cancellationToken);
        var limitResult = TaxonomyRules.EnsureWithinLimit(count + 1);
        if (limitResult.IsFailure)
        {
            // Código de dominio Taxonomy.LimitExceeded (fuente única; Api → 422 TaxonomyLimitExceeded).
            return Result.Failure<Category>(limitResult.Error);
        }

        // Unicidad optimista (regla 2): el árbitro final ante carreras es el índice único.
        var existing = await categories.GetByNameKeyAsync(
            organizationId, nameResult.Value.NameKey, cancellationToken);
        if (existing is not null)
        {
            return Result.Failure<Category>(TaxonomyErrors.CategoryDuplicateName);
        }

        // Creación vía raíz (invariantes de forma en Domain; emite CategoryCreated).
        var createResult = Category.Create(
            organizationId, nameResult.Value.Value, request.Description, clock);
        if (createResult.IsFailure)
        {
            return Result.Failure<Category>(createResult.Error);
        }

        var category = createResult.Value;

        await categories.AddAsync(category, cancellationToken);
        // Commit único del caso de uso (spec 016, D2).
        await unitOfWork.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(category, cancellationToken);

        return Result.Success(category);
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
