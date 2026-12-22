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
/// Listado COMPLETO de categorías del tenant (spec 005, US-2): <c>GET /api/v1/categories</c>.
/// Incluye activas e inactivas (el Admin las ve todas; el filtrado por <c>is-active</c> de los
/// formularios de 006 lo hace el consumidor). Sin paginación: la regla de dominio 3 (≤200 por
/// tipo) acota la lista. Orden de presentación: <c>NameKey</c> (comparación ordinal sobre la
/// forma normalizada; independiente de collations del motor, dual-BD).
/// </summary>
/// <remarks>
/// <para>
/// <b>Semilla perezosa D3 (US-1)</b>: si el tenant NO tiene NINGUNA categoría, el primer GET las
/// siembra — materializa los <see cref="TaxonomyDefaults"/> vía <c>Category.Create</c> y
/// persiste el juego completo en la MISMA transacción (todo-o-nada), emite los
/// <c>CategoryCreated</c> normales y RELEE antes de responder. Si el INSERT colisiona con el
/// índice único (carrera de dos GET paralelos), el repositorio traduce la violación a
/// <see cref="CategoryNameConflictException"/>: el handler captura, RELEE el juego del ganador
/// y responde 200 SIN error ni eventos propios (idempotente; la semilla del ganador ya
/// emitió los suyos y su auditoría). Si el tenant tiene ALGUNA categoría (aunque sea una del
/// Admin), NO se siembra nada (todo-o-nada, no rellena faltantes).
/// </para>
/// <para>
/// El <paramref name="TenantId"/> NO viaja en la petición: el handler lo toma SIEMPRE de
/// <see cref="ITenantContext"/> (derivado del JWT, AGENTS §15). El <paramref name="ActorId"/>
/// lo aporta la Api desde el token y solo alimenta la auditoría de la semilla.
/// </para>
/// </remarks>
public sealed record ListCategoriesQuery(Guid ActorId) : IQuery<Result<CategoryList>>;

/// <summary>
/// Resultado de la query. <see cref="SeededNames"/> solo contiene los nombres sembrados POR
/// ESTA petición (vacío si el tenant ya tenía categorías o si esta petición perdió la carrera
/// de la semilla): lo consume el behavior de auditoría para la entrada <c>TaxonomySeeded</c>.
/// </summary>
public sealed record CategoryList(IReadOnlyList<Category> Items, IReadOnlyList<string> SeededNames);

public sealed class ListCategoriesQueryValidator : AbstractValidator<ListCategoriesQuery>
{
    public ListCategoriesQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
    }
}

public sealed class ListCategoriesQueryHandler(
    ICategoryRepository categories,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<ListCategoriesQuery, Result<CategoryList>>
{
    public async Task<Result<CategoryList>> Handle(ListCategoriesQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<CategoryList>(TaxonomyErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        var entries = await categories.ListAsync(organizationId, cancellationToken);

        IReadOnlyList<string> seededNames = [];
        if (entries.Count == 0)
        {
            var seedResult = await SeedDefaultsAsync(organizationId, request, cancellationToken);
            if (seedResult is { IsSuccess: true } success)
            {
                // Relectura tras la escritura (US-1: la respuesta YA contiene los defaults).
                // En la carrera perdida success.Value es vacío (no audita esta petición).
                entries = await categories.ListAsync(organizationId, cancellationToken);
                seededNames = success.Value;
            }
            else
            {
                return Result.Failure<CategoryList>(seedResult.Error);
            }
        }

        return Result.Success(new CategoryList(Order(entries), seededNames));
    }

    private async Task<Result<IReadOnlyList<string>>> SeedDefaultsAsync(
        OrganizationId organizationId,
        ListCategoriesQuery request,
        CancellationToken cancellationToken)
    {
        var seeded = new List<Category>(TaxonomyDefaults.Categories.Count);
        foreach (var definition in TaxonomyDefaults.Categories)
        {
            // D5: los nombres semilla son datos del tenant (español, estables, editables); la
            // creación es una creación NORMAL de la raíz (emite CategoryCreated; no hay evento
            // propio de semilla, spec §3). Los defaults son invariantes válidos: un fallo aquí
            // sería un defecto, no un caso de negocio — se propaga tal cual.
            var createResult = Category.Create(organizationId, definition.Name, definition.Description, clock);
            if (createResult.IsFailure)
            {
                return Result.Failure<IReadOnlyList<string>>(createResult.Error);
            }

            seeded.Add(createResult.Value);
        }

        await categories.AddRangeAsync(seeded, cancellationToken);

        try
        {
            // Commit único del caso de uso (spec 016, D2).
            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch (CategoryNameConflictException)
        {
            // Carrera US-1: otra petición sembró primero y el índice único absorbió el INSERT.
            // El SaveChanges fallido no persistió nada de ESTA petición (transacción completa);
            // el releyente queda implícito en el flujo principal (relee y responde los defaults
            // del ganador sin error, sin eventos ni auditoría propios).
            return Result.Success<IReadOnlyList<string>>([]);
        }

        await PublishDomainEventsAsync(seeded, cancellationToken);

        return Result.Success<IReadOnlyList<string>>(seeded.Select(category => category.Name.Value).ToArray());
    }

    private async Task PublishDomainEventsAsync(IReadOnlyList<Category> seeded, CancellationToken cancellationToken)
    {
        foreach (var category in seeded)
        {
            foreach (var domainEvent in category.DomainEvents.ToArray())
            {
                await publisher.Publish(domainEvent, cancellationToken);
            }

            category.ClearDomainEvents();
        }
    }

    /// <summary>Orden de presentación US-2: por <c>NameKey</c> (ordinal sobre la forma normalizada).</summary>
    private static IReadOnlyList<Category> Order(IReadOnlyList<Category> entries) =>
        entries.OrderBy(category => category.NameKey, StringComparer.Ordinal).ToArray();
}
