using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.Events;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>US-1 (semilla perezosa D3) y US-2 (listado completo) para categorías.</summary>
public class ListCategoriesTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public ListCategoriesTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (la carrera de la semilla se dispara en ese save).
        _uow = new FakeUnitOfWork(_categories.SaveChangesAsync);
    }

    private ListCategoriesQueryHandler CreateHandler() => new(_categories, _tenant, _uow, _clock, _publisher);

    private static ListCategoriesQuery Query(Guid actorId = default) =>
        new(actorId == default ? Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001") : actorId);

    [Fact]
    public async Task Handle_EmptyTenant_SeedsFiveDefaultsAndReturnsThem()
    {
        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().HaveCount(5);
        result.Value.SeededNames.Should().HaveCount(5);

        // Orden US-2 por NameKey (ordinal sobre la forma normalizada).
        result.Value.Items.Select(category => category.Name.Value).Should().Equal(
            "Cuentas y accesos", "Hardware", "Otro", "Redes y conectividad", "Software");

        // D5: la semilla son datos del tenant (creaciones NORMALES): activas, del tenant, con
        // CreatedAt del reloj, y ninguna marcada especial.
        result.Value.Items.Should().OnlyContain(category =>
            category.IsActive
            && category.OrganizationId.Equals(Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId.From(TestTenants.TenantA))
            && category.CreatedAt == _clock.UtcNow);

        // La semilla es un único commit del caso de uso (spec 016, T1).
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_EmptyTenant_PublishesFiveCategoryCreatedEvents()
    {
        await CreateHandler().Handle(Query(), default);

        _publisher.Published.Should().HaveCount(5);
        _publisher.Published.OfType<CategoryCreated>().Select(@event => @event.OrganizationId.Value)
            .Should().OnlyContain(id => id == TestTenants.TenantA);
    }

    [Fact]
    public async Task Handle_TenantWithExistingEntry_DoesNotSeed()
    {
        // Todo-o-nada: aunque falten los defaults, NO rellena faltantes (una sola del Admin).
        _categories.SeedCommitted([TestTaxonomy.Category("Personalizada")]);

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle().Which.Name.Value.Should().Be("Personalizada");
        result.Value.SeededNames.Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_TenantIsolation_ReturnsOnlyOwnEntries()
    {
        _categories.SeedCommitted(
        [
            TestTaxonomy.Category("DeTenantA", TestTenants.TenantA),
            TestTaxonomy.Category("DeTenantB", TestTenants.TenantB),
        ]);

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(category => category.Name.Value)
            .Should().Equal(["DeTenantA"]);
    }

    [Fact]
    public async Task Handle_LostSeedRace_ReReadsWinnerDefaultsIdempotently()
    {
        // Carrera US-1: ESTA petición lee vacío, encola su semilla y al hacer commit otra
        // petición ya confirmó la suya (el índice único rechaza el INSERT). El handler debe
        // capturar el conflicto traducido, releer y responder 200 sin error, con UN solo juego
        // de defaults, sin eventos ni auditoría propios.
        _categories.CommitRaceWinner = () =>
        {
            var defaults = TaxonomyDefaults.Categories
                .Select(definition => TestTaxonomy.Category(definition.Name, TestTenants.TenantA, definition.Description));
            _categories.SeedCommitted(defaults);
        };

        var result = await CreateHandler().Handle(Query(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().HaveCount(5);
        result.Value.SeededNames.Should().BeEmpty(); // ESTA petición no sembró
        _categories.CommittedCount.Should().Be(5);   // exactamente UN juego de defaults
        result.Value.Items.Select(category => category.Name.Value).Should().OnlyHaveUniqueItems();
        _publisher.Published.Should().BeEmpty(); // los eventos los emitió el ganador
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new ListCategoriesQueryHandler(
            _categories, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Query(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
    }
}
