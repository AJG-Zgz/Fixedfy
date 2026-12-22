using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing.Events;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>US-3 (crear categoría) y reglas 2/3 de dominio, a nivel de caso de uso.</summary>
public class CreateCategoryTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public CreateCategoryTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (misma simulación de índice único/carreras).
        _uow = new FakeUnitOfWork(_categories.SaveChangesAsync);
    }

    private CreateCategoryCommandHandler CreateHandler() => new(_categories, _tenant, _uow, _clock, _publisher);

    private static CreateCategoryCommand Command(string name = "Software", string? description = null) =>
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), name, description);

    [Fact]
    public async Task Handle_ValidCommand_CreatesActiveTrimmedCategory()
    {
        var result = await CreateHandler().Handle(Command("  Software  ", "  Herramientas  "), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Name.Value.Should().Be("Software");
        result.Value.NameKey.Should().Be("SOFTWARE");
        result.Value.Description!.Value.Should().Be("Herramientas");
        result.Value.IsActive.Should().BeTrue();
        result.Value.CreatedAt.Should().Be(_clock.UtcNow);

        _categories.CommittedCount.Should().Be(1);
        _uow.CommitCalls.Should().Be(1); // commit único del caso de uso
    }

    [Fact]
    public async Task Handle_ValidCommand_PublishesCategoryCreatedEventAfterCommit()
    {
        var result = await CreateHandler().Handle(Command(), default);

        var @event = _publisher.Published.OfType<CategoryCreated>().Should().ContainSingle().Subject;
        @event.CategoryId.Equals(result.Value.Id).Should().BeTrue();
        @event.OrganizationId.Value.Should().Be(TestTenants.TenantA);
        result.Value.DomainEvents.Should().BeEmpty(); // publicados y limpiados
    }

    [Fact]
    public async Task Handle_ExactDuplicateName_ReturnsCategoryDuplicateName()
    {
        _categories.SeedCommitted([TestTaxonomy.Category("Software")]);

        var result = await CreateHandler().Handle(Command("Software"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.DuplicateName");
        _categories.CommittedCount.Should().Be(1); // nada se crea (US-3)
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_DuplicateNameCaseAndSpaceInsensitive_ReturnsCategoryDuplicateName()
    {
        // US-3: "software" vs "Software" (y espacios) colisionan vía NameKey sin collations.
        _categories.SeedCommitted([TestTaxonomy.Category("Software")]);

        var result = await CreateHandler().Handle(Command("  software  "), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.DuplicateName");
    }

    [Fact]
    public async Task Handle_DuplicateAgainstInactiveEntry_ReturnsCategoryDuplicateName()
    {
        // US-3: el duplicado colisiona también con entradas INACTIVAS (mismo NameKey).
        _categories.SeedCommitted([TestTaxonomy.Category("Software", isActive: false)]);

        var result = await CreateHandler().Handle(Command("Software"), default);

        result.Error.Code.Should().Be("Category.DuplicateName");
    }

    [Fact]
    public async Task Handle_CountAt200_ReturnsTaxonomyLimitExceeded()
    {
        // Regla 3: la entrada NÚMERO 201 es la que falla (conteo resultante, US-3).
        var full = Enumerable.Range(1, 200)
            .Select(index => TestTaxonomy.Category($"Categoría {index:000}"))
            .ToArray();
        _categories.SeedCommitted(full);

        var result = await CreateHandler().Handle(Command("La 201"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Taxonomy.LimitExceeded"); // fuente única: Domain
        _categories.CommittedCount.Should().Be(200);
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CountAt199_AcceptsEntry200()
    {
        var almost = Enumerable.Range(1, 199)
            .Select(index => TestTaxonomy.Category($"Categoría {index:000}"))
            .ToArray();
        _categories.SeedCommitted(almost);

        var result = await CreateHandler().Handle(Command("La 200"), default);

        result.IsSuccess.Should().BeTrue();
        _categories.CommittedCount.Should().Be(200);
    }

    [Fact]
    public async Task Handle_TenantIsolation_DoesNotCollideWithOtherTenantNames()
    {
        // La unicidad es POR TENANT: el mismo nombre en B no bloquea a A.
        _categories.SeedCommitted([TestTaxonomy.Category("Software", TestTenants.TenantB)]);

        var result = await CreateHandler().Handle(Command("Software"), default);

        result.IsSuccess.Should().BeTrue();
        _categories.CommittedCount.Should().Be(2);
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new CreateCategoryCommandHandler(
            _categories, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Command(), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_NameTooLong_ReturnsFailureWithoutPersisting()
    {
        // Defensa en profundidad a nivel handler (la Api ya habría respondido 400 por el validador).
        var result = await CreateHandler().Handle(Command(new string('x', 101)), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TaxonomyName.TooLong");
        _uow.CommitCalls.Should().Be(0);
    }
}
