using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.Events;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>US-4 (editar/desactivar/reactivar prioridad) con NotFound uniforme sin oráculo.</summary>
public class UpdatePriorityTests
{
    private static readonly DateTimeOffset Later = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FixedClock _clock = new(Later);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryPriorityRepository _priorities = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public UpdatePriorityTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (misma simulación de índice único).
        _uow = new FakeUnitOfWork(_priorities.SaveChangesAsync);
    }

    private UpdatePriorityCommandHandler CreateHandler() => new(_priorities, _tenant, _uow, _clock, _publisher);

    private Priority Existing(string name = "Media", int sortOrder = 2, bool isActive = true)
    {
        var priority = TestTaxonomy.Priority(name, sortOrder, TestTenants.TenantA, isActive);
        _priorities.SeedCommitted([priority]);
        return priority;
    }

    private static UpdatePriorityCommand Command(
        Guid priorityId,
        string? name = null,
        int? sortOrder = null,
        bool? isActive = null) =>
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), priorityId, name, sortOrder, isActive);

    [Fact]
    public async Task Handle_OnlySortOrder_ChangesOrderAndKeepsName()
    {
        var priority = Existing();

        var result = await CreateHandler().Handle(Command(priority.Id.Value, sortOrder: 9), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Priority.SortOrder.Value.Should().Be(9);
        result.Value.Priority.Name.Value.Should().Be("Media");
        result.Value.Priority.UpdatedAt.Should().Be(Later);
        result.Value.PreviousSortOrder.Should().Be(2);
        result.Value.PreviousName.Should().BeNull();

        _publisher.Published.OfType<PriorityUpdated>().Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_OnlyName_Renames()
    {
        var priority = Existing();

        var result = await CreateHandler().Handle(Command(priority.Id.Value, name: " Normal "), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Priority.Name.Value.Should().Be("Normal");
        result.Value.Priority.NameKey.Should().Be("NORMAL");
        result.Value.Priority.SortOrder.Value.Should().Be(2);
        result.Value.PreviousName.Should().Be("Media");
        result.Value.PreviousSortOrder.Should().BeNull();
    }

    [Fact]
    public async Task Handle_OnlyIsActiveFalse_Deactivates()
    {
        var priority = Existing();

        var result = await CreateHandler().Handle(Command(priority.Id.Value, isActive: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Priority.IsActive.Should().BeFalse();
        _priorities.CommittedCount.Should().Be(1); // D2: nada se borra
    }

    [Fact]
    public async Task Handle_CombinedPatch_AppliesAllPresentFields()
    {
        var priority = Existing();

        var result = await CreateHandler().Handle(
            Command(priority.Id.Value, name: "Critica", sortOrder: 50, isActive: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Priority.Name.Value.Should().Be("Critica");
        result.Value.Priority.SortOrder.Value.Should().Be(50);
        result.Value.Priority.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_UnknownId_ReturnsPriorityNotFound()
    {
        var result = await CreateHandler().Handle(Command(Guid.NewGuid(), name: "X"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.NotFound");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CrossTenantId_ReturnsIdenticalNotFoundError()
    {
        var otherTenant = TestTaxonomy.Priority("Ajena", 1, TestTenants.TenantB);
        _priorities.SeedCommitted([otherTenant]);

        var unknown = await CreateHandler().Handle(Command(Guid.NewGuid(), name: "X"), default);
        var crossTenant = await CreateHandler().Handle(Command(otherTenant.Id.Value, name: "X"), default);

        crossTenant.Error.Code.Should().Be(unknown.Error.Code);
        crossTenant.Error.Description.Should().Be(unknown.Error.Description);
        crossTenant.Error.Code.Should().Be("Priority.NotFound");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_RenameToExistingName_ReturnsDuplicateNameAndPersistsNothing()
    {
        var renamed = Existing("Media");
        var other = Existing("Alta", 3);

        var result = await CreateHandler().Handle(Command(renamed.Id.Value, name: "alta"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Priority.DuplicateName"); // US-4 → 409
        _uow.CommitCalls.Should().Be(0); // NADA persistido
        other.Id.Value.Should().NotBe(renamed.Id.Value);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_RenameToSameName_ExcludingSelf_Succeeds()
    {
        var priority = Existing("Media");

        var result = await CreateHandler().Handle(Command(priority.Id.Value, name: "media"), default);

        result.IsSuccess.Should().BeTrue();
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_SortOrderOutOfRange_ReturnsDomainFailureWithoutPersisting()
    {
        var priority = Existing();

        var below = await CreateHandler().Handle(Command(priority.Id.Value, sortOrder: 0), default);
        var above = await CreateHandler().Handle(Command(priority.Id.Value, sortOrder: 101), default);

        below.Error.Code.Should().Be("Priority.InvalidSortOrder");
        above.Error.Code.Should().Be("Priority.InvalidSortOrder");
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new UpdatePriorityCommandHandler(
            _priorities, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Command(Guid.NewGuid(), name: "X"), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
    }
}
