using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.Events;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>US-1 (semilla perezosa D3, independiente de la de categorías) y US-2 para prioridades.</summary>
public class ListPrioritiesTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryPriorityRepository _priorities = new();
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public ListPrioritiesTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (la carrera de la semilla se dispara en ese save).
        _uow = new FakeUnitOfWork(_priorities.SaveChangesAsync);
    }

    private ListPrioritiesQueryHandler CreateHandler() => new(_priorities, _tenant, _uow, _clock, _publisher);

    private static ListPrioritiesQuery Query() =>
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"));

    [Fact]
    public async Task Handle_EmptyTenant_SeedsFourDefaultsInSortOrder()
    {
        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().HaveCount(4);
        result.Value.SeededNames.Should().HaveCount(4);

        // Orden US-2: SortOrder ascendente (1..4) y, en empates, NameKey.
        result.Value.Items.Select(priority => (Name: priority.Name.Value, Order: priority.SortOrder.Value)).Should().Equal(
            ("Baja", 1), ("Media", 2), ("Alta", 3), ("Crítica", 4));

        result.Value.Items.Should().OnlyContain(priority =>
            priority.IsActive
            && priority.OrganizationId.Equals(Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(TestTenants.TenantA))
            && priority.CreatedAt == _clock.UtcNow);
    }

    [Fact]
    public async Task Handle_EmptyTenant_PublishesFourPriorityCreatedEvents()
    {
        await CreateHandler().Handle(Query(), default);

        _publisher.Published.Should().HaveCount(4);
        _publisher.Published.OfType<PriorityCreated>().Select(@event => @event.OrganizationId.Value)
            .Should().OnlyContain(id => id == TestTenants.TenantA);
    }

    [Fact]
    public async Task Handle_TenantWithExistingPriority_DoesNotSeed()
    {
        _priorities.SeedCommitted([TestTaxonomy.Priority("Urgente", 5)]);

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle().Which.Name.Value.Should().Be("Urgente");
        result.Value.SeededNames.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_TenantWithCategoriesButNoPriorities_StillSeedsPriorities()
    {
        // US-1: la semilla de prioridades es INDEPENDIENTE de la de categorías.
        _categories.SeedCommitted([TestTaxonomy.Category("Personalizada")]);

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().HaveCount(4);
        result.Value.SeededNames.Should().HaveCount(4);
    }

    [Fact]
    public async Task Handle_TenantIsolation_ReturnsOnlyOwnEntries()
    {
        _priorities.SeedCommitted(
        [
            TestTaxonomy.Priority("DeTenantA", 1, TestTenants.TenantA),
            TestTaxonomy.Priority("DeTenantB", 1, TestTenants.TenantB),
        ]);

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(priority => priority.Name.Value).Should().Equal(["DeTenantA"]);
    }

    [Fact]
    public async Task Handle_LostSeedRace_ReReadsWinnerDefaultsIdempotently()
    {
        _priorities.CommitRaceWinner = () =>
        {
            var defaults = TaxonomyDefaults.Priorities
                .Select(definition => TestTaxonomy.Priority(definition.Name, definition.SortOrder, TestTenants.TenantA));
            _priorities.SeedCommitted(defaults);
        };

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().HaveCount(4);
        result.Value.SeededNames.Should().BeEmpty();
        _priorities.CommittedCount.Should().Be(4);
        result.Value.Items.Select(priority => priority.Name.Value).Should().OnlyHaveUniqueItems();
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new ListPrioritiesQueryHandler(
            _priorities, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Query(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
    }
}
