using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing.Events;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>US-3 (crear prioridad) y reglas 2/3/4 de dominio, a nivel de caso de uso.</summary>
public class CreatePriorityTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryPriorityRepository _priorities = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public CreatePriorityTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (misma simulación de índice único/carreras).
        _uow = new FakeUnitOfWork(_priorities.SaveChangesAsync);
    }

    private CreatePriorityCommandHandler CreateHandler() => new(_priorities, _tenant, _uow, _clock, _publisher);

    private static CreatePriorityCommand Command(string name = "Urgente", int sortOrder = 7) =>
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), name, sortOrder);

    [Fact]
    public async Task Handle_ValidCommand_CreatesActivePriorityWithSortOrder()
    {
        var result = await CreateHandler().Handle(Command("  Urgente  ", 7), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Name.Value.Should().Be("Urgente");
        result.Value.NameKey.Should().Be("URGENTE");
        result.Value.SortOrder.Value.Should().Be(7);
        result.Value.IsActive.Should().BeTrue();
        result.Value.CreatedAt.Should().Be(_clock.UtcNow);

        _priorities.CommittedCount.Should().Be(1);
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_ValidCommand_PublishesPriorityCreatedEventAfterCommit()
    {
        var result = await CreateHandler().Handle(Command(), default);

        var @event = _publisher.Published.OfType<PriorityCreated>().Should().ContainSingle().Subject;
        @event.PriorityId.Equals(result.Value.Id).Should().BeTrue();
        @event.OrganizationId.Value.Should().Be(TestTenants.TenantA);
    }

    [Fact]
    public async Task Handle_DuplicateName_ReturnsPriorityDuplicateName()
    {
        _priorities.SeedCommitted([TestTaxonomy.Priority("Urgente", 1)]);

        var result = await CreateHandler().Handle(Command("uRGENTE"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.DuplicateName");
        _priorities.CommittedCount.Should().Be(1);
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CountAt200_ReturnsTaxonomyLimitExceeded()
    {
        var full = Enumerable.Range(1, 200)
            .Select(index => TestTaxonomy.Priority($"Prioridad {index:000}", (index % 100) + 1))
            .ToArray();
        _priorities.SeedCommitted(full);

        var result = await CreateHandler().Handle(Command("La 201"), default);

        result.Error.Code.Should().Be("Taxonomy.LimitExceeded");
        _priorities.CommittedCount.Should().Be(200);
    }

    [Fact]
    public async Task Handle_CountAt199_AcceptsEntry200()
    {
        var almost = Enumerable.Range(1, 199)
            .Select(index => TestTaxonomy.Priority($"Prioridad {index:000}", (index % 100) + 1))
            .ToArray();
        _priorities.SeedCommitted(almost);

        var result = await CreateHandler().Handle(Command("La 200"), default);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_TenantIsolation_DoesNotCollideWithOtherTenantNames()
    {
        _priorities.SeedCommitted([TestTaxonomy.Priority("Urgente", 1, TestTenants.TenantB)]);

        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        _priorities.CommittedCount.Should().Be(2);
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new CreatePriorityCommandHandler(
            _priorities, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Command(), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_SortOrderOutOfRange_ReturnsDomainFailureWithoutPersisting()
    {
        // Defensa en profundidad: el validador de forma ya responde 400; el VO re-valida aquí.
        var below = await CreateHandler().Handle(Command(sortOrder: 0), default);
        var above = await CreateHandler().Handle(Command(sortOrder: 101), default);

        below.Error.Code.Should().Be("Priority.InvalidSortOrder");
        above.Error.Code.Should().Be("Priority.InvalidSortOrder");
        _uow.CommitCalls.Should().Be(0);
        _priorities.CommittedCount.Should().Be(0);
    }
}
