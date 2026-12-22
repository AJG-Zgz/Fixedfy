using Fixedfy.Application.Ticketing.Behaviors;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using FluentAssertions;
using Xunit;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Auditoría transversal de la taxonomía (spec 005, §9): réplica del patrón del behavior de
/// Identity — acciones canónicas, diff solo con cambios de taxonomía (sin PII), variantes
/// Failed forenses, TaxonomySeeded solo en la petición que sembró.
/// </summary>
public class TaxonomyAuditingBehaviorTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly RecordingTaxonomyAuditLogger _audit = new();
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly InMemoryPriorityRepository _priorities = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public TaxonomyAuditingBehaviorTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save de
        // AMBOS repositorios en memoria (los handlers solo tocan uno).
        _uow = new FakeUnitOfWork(_categories.SaveChangesAsync, _priorities.SaveChangesAsync);
    }

    private TaxonomyAuditingBehavior<TRequest, TResponse> Behavior<TRequest, TResponse>()
        where TRequest : notnull =>
        new(_audit, _tenant, _clock);

    [Fact]
    public async Task Handle_CategoryCreated_WritesAuditWithActorAndTenant()
    {
        var handler = new CreateCategoryCommandHandler(_categories, _tenant, _uow, _clock, _publisher);
        var command = new CreateCategoryCommand(Actor, "Software", null);
        var response = await handler.Handle(command, default);

        await Behavior<CreateCategoryCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Category>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("CategoryCreated");
        entry.Entity.Should().Be("Category");
        entry.EntityId.Should().Be(response.Value.Id.Value.ToString());
        entry.TenantId.Should().Be(TestTenants.TenantA);
        entry.ActorId.Should().Be(Actor);
        entry.OccurredAt.Should().Be(Now);
        // BE-AUD-01 (017): el nombre es texto libre del usuario — el diff lleva su LONGITUD.
        entry.Diff.Should().Contain("\"nameLength\":8"); // "Software" → 8
        entry.Diff.Should().NotContain("Software");
    }

    [Fact]
    public async Task Handle_CreateFailed_WritesFailedAuditWithReason()
    {
        _categories.SeedCommitted([TestTaxonomy.Category("Software")]);
        var handler = new CreateCategoryCommandHandler(_categories, _tenant, _uow, _clock, _publisher);
        var command = new CreateCategoryCommand(Actor, "Software", null);
        var response = await handler.Handle(command, default);

        await Behavior<CreateCategoryCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Category>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("CategoryCreateFailed"); // valor forense, patrón 002/003
        entry.Diff.Should().Contain("Category.DuplicateName");
        entry.EntityId.Should().BeNull(); // no se creó nada
    }

    [Fact]
    public async Task Handle_UpdateCategory_WritesOldNewDiffOfPresentFields()
    {
        var category = TestTaxonomy.Category("Software", TestTenants.TenantA, "Herramientas");
        _categories.SeedCommitted([category]);

        var handler = new UpdateCategoryCommandHandler(_categories, _tenant, _uow, _clock, _publisher);
        var command = new UpdateCategoryCommand(Actor, category.Id.Value, Name: "Sistemas");
        var response = await handler.Handle(command, default);

        await Behavior<UpdateCategoryCommand, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Commands.UpdatedCategory>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("CategoryUpdated");
        entry.Diff.Should().Contain("Software").And.Contain("Sistemas"); // old→new
        entry.Diff.Should().NotContain("Herramientas"); // solo campos PRESENTES en el PATCH
        entry.EntityId.Should().Be(category.Id.Value.ToString());
    }

    [Fact]
    public async Task Handle_UpdateFailed_WritesFailedAudit()
    {
        var renamed = TestTaxonomy.Category("Software", TestTenants.TenantA);
        var other = TestTaxonomy.Category("Hardware", TestTenants.TenantA);
        _categories.SeedCommitted([renamed, other]);

        var handler = new UpdateCategoryCommandHandler(_categories, _tenant, _uow, _clock, _publisher);
        var command = new UpdateCategoryCommand(Actor, renamed.Id.Value, Name: "Hardware"); // 409
        var response = await handler.Handle(command, default);

        await Behavior<UpdateCategoryCommand, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Commands.UpdatedCategory>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("CategoryUpdateFailed");
        entry.Diff.Should().Contain("Category.DuplicateName");
        // BE-AUD-01 (017): el intento fallido registra la LONGITUD del nombre pedido, jamás el
        // texto (que es libre del usuario — hostil potencial).
        entry.Diff.Should().Contain("\"nameLength\":8"); // "Hardware" → 8
        entry.Diff.Should().NotContain("Hardware");
    }

    /// <summary>BE-AUD-01 (017): el diff del intento fallido de update JAMÁS porta el nombre ni
    /// la descripción del usuario (texto libre) — solo sus longitudes.</summary>
    [Fact]
    public async Task Handle_UpdateFailed_NeverCarriesUserFreeTextInDiff()
    {
        const string duplicateName = "CATEGORIA-DUPLICADA-SECRETA";
        const string freeDescription = "DESCRIPCION-LIBRE-CON-DATOS-SENSIBLES-<script>";

        var renamed = TestTaxonomy.Category("Software", TestTenants.TenantA);
        var other = TestTaxonomy.Category(duplicateName, TestTenants.TenantA); // colisión → 409
        _categories.SeedCommitted([renamed, other]);

        var handler = new UpdateCategoryCommandHandler(_categories, _tenant, _uow, _clock, _publisher);
        var command = new UpdateCategoryCommand(Actor, renamed.Id.Value, Name: duplicateName, Description: freeDescription);
        var response = await handler.Handle(command, default);
        response.IsFailure.Should().BeTrue(); // la carrera del test depende del fallo

        await Behavior<UpdateCategoryCommand, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Commands.UpdatedCategory>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("CategoryUpdateFailed");
        Assert.NotNull(entry.Diff);
        Assert.DoesNotContain(duplicateName, entry.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain(freeDescription, entry.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("CATEGORIA-DUPLICADA", entry.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("DESCRIPCION-LIBRE", entry.Diff, StringComparison.Ordinal);
        Assert.Contains("\"nameLength\"", entry.Diff, StringComparison.Ordinal);
        Assert.Contains("\"descriptionLength\"", entry.Diff, StringComparison.Ordinal);
        entry.Diff.Should().Contain("Category.DuplicateName");
    }

    [Fact]
    public async Task Handle_Seed_WritesTaxonomySeededWithNames()
    {
        var handler = new ListCategoriesQueryHandler(_categories, _tenant, _uow, _clock, _publisher);
        var query = new ListCategoriesQuery(Actor);
        var response = await handler.Handle(query, default);

        await Behavior<ListCategoriesQuery, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Queries.CategoryList>>()
            .Handle(query, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("TaxonomySeeded");
        entry.Entity.Should().Be("Category");
        entry.EntityId.Should().BeNull(); // acción agregada sobre el conjunto sembrado
        entry.ActorId.Should().Be(Actor);
        entry.TenantId.Should().Be(TestTenants.TenantA);
        entry.Diff.Should().Contain("Hardware").And.Contain("Software");
    }

    [Fact]
    public async Task Handle_NonSeededQuery_WritesNoAudit()
    {
        _categories.SeedCommitted([TestTaxonomy.Category("Personalizada")]);

        var handler = new ListCategoriesQueryHandler(_categories, _tenant, _uow, _clock, _publisher);
        var query = new ListCategoriesQuery(Actor);
        var response = await handler.Handle(query, default);

        await Behavior<ListCategoriesQuery, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Queries.CategoryList>>()
            .Handle(query, () => Task.FromResult(response), default);

        _audit.Entries.Should().BeEmpty(); // §9: lecturas sin auditoría
    }

    [Fact]
    public async Task Handle_LostRace_WritesNoSeedAudit()
    {
        _categories.CommitRaceWinner = () =>
        {
            var defaults = TaxonomyDefaults.Categories
                .Select(definition => TestTaxonomy.Category(definition.Name, TestTenants.TenantA, definition.Description));
            _categories.SeedCommitted(defaults);
        };

        var handler = new ListCategoriesQueryHandler(_categories, _tenant, _uow, _clock, _publisher);
        var query = new ListCategoriesQuery(Actor);
        var response = await handler.Handle(query, default);

        await Behavior<ListCategoriesQuery, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Queries.CategoryList>>()
            .Handle(query, () => Task.FromResult(response), default);

        _audit.Entries.Should().BeEmpty(); // la auditoría de la semilla la escribió el ganador
    }

    [Fact]
    public async Task Handle_PrioritySeed_WritesTaxonomySeededAsPriority()
    {
        var handler = new ListPrioritiesQueryHandler(_priorities, _tenant, _uow, _clock, _publisher);
        var query = new ListPrioritiesQuery(Actor);
        var response = await handler.Handle(query, default);

        await Behavior<ListPrioritiesQuery, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Queries.PriorityList>>()
            .Handle(query, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("TaxonomySeeded");
        entry.Entity.Should().Be("Priority");

        // El serializador por defecto escapa el no-ASCII ("Cr\u00EDtica"): verificamos por JSON.
        var seeded = System.Text.Json.JsonDocument
            .Parse(entry.Diff!).RootElement.GetProperty("seeded").EnumerateArray()
            .Select(node => node.GetString())
            .ToArray();
        seeded.Should().Equal(["Baja", "Media", "Alta", "Crítica"]);
    }

    [Fact]
    public async Task Handle_UnrelatedRequest_WritesNoAudit()
    {
        var behavior = new TaxonomyAuditingBehavior<DummyRequest, string>(_audit, _tenant, _clock);

        var response = await behavior.Handle(new DummyRequest(), () => Task.FromResult("ok"), default);

        response.Should().Be("ok");
        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_PriorityCreateFailed_WritesFailedAudit()
    {
        _priorities.SeedCommitted([TestTaxonomy.Priority("Urgente", 1)]);
        var handler = new CreatePriorityCommandHandler(_priorities, _tenant, _uow, _clock, _publisher);
        var command = new CreatePriorityCommand(Actor, "Urgente", 5);
        var response = await handler.Handle(command, default);

        await Behavior<CreatePriorityCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Priority>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("PriorityCreateFailed");
        entry.Diff.Should().Contain("Priority.DuplicateName");
        // BE-AUD-01 (017): el nombre pedido es texto libre del usuario — solo su longitud.
        entry.Diff.Should().Contain("\"nameLength\":7"); // "Urgente" → 7
        entry.Diff.Should().NotContain("Urgente");
    }

    [Fact]
    public async Task Handle_UpdatePriority_WritesOldNewDiff()
    {
        var priority = TestTaxonomy.Priority("Media", 2, TestTenants.TenantA);
        _priorities.SeedCommitted([priority]);

        var handler = new UpdatePriorityCommandHandler(_priorities, _tenant, _uow, _clock, _publisher);
        var command = new UpdatePriorityCommand(Actor, priority.Id.Value, SortOrder: 9);
        var response = await handler.Handle(command, default);

        await Behavior<UpdatePriorityCommand, Fixedfy.Domain.Common.Result<Fixedfy.Application.Ticketing.Commands.UpdatedPriority>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("PriorityUpdated");
        entry.Diff.Should().Contain("\"previous\":2").And.Contain("\"current\":9"); // old→new del sortOrder
    }

    private sealed record DummyRequest;
}
