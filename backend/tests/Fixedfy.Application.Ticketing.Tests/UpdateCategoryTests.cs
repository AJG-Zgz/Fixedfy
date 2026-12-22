using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.Events;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>US-4 (editar/desactivar/reactivar categoría) con NotFound uniforme sin oráculo.</summary>
public class UpdateCategoryTests
{
    private static readonly DateTimeOffset Later = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FixedClock _clock = new(Later);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public UpdateCategoryTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (misma simulación de índice único).
        _uow = new FakeUnitOfWork(_categories.SaveChangesAsync);
    }

    private UpdateCategoryCommandHandler CreateHandler() => new(_categories, _tenant, _uow, _clock, _publisher);

    private Category Existing(
        string name = "Software",
        string? description = "Herramientas",
        bool isActive = true)
    {
        var category = TestTaxonomy.Category(name, TestTenants.TenantA, description, isActive);
        _categories.SeedCommitted([category]);
        return category;
    }

    private static UpdateCategoryCommand Command(
        Guid categoryId,
        string? name = null,
        string? description = null,
        bool? isActive = null) =>
        new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), categoryId, name, description, isActive);

    [Fact]
    public async Task Handle_OnlyName_RenamesAndKeepsOtherFields()
    {
        var category = Existing();

        var result = await CreateHandler().Handle(Command(category.Id.Value, name: "  Sistemas  "), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.Name.Value.Should().Be("Sistemas");
        result.Value.Category.NameKey.Should().Be("SISTEMAS");
        result.Value.Category.Description!.Value.Should().Be("Herramientas"); // no tocado
        result.Value.Category.IsActive.Should().BeTrue();
        result.Value.Category.UpdatedAt.Should().Be(Later);
        result.Value.PreviousName.Should().Be("Software"); // solo para el diff de auditoría
        result.Value.PreviousDescription.Should().BeNull();
        result.Value.PreviousIsActive.Should().BeNull();

        var @event = _publisher.Published.OfType<CategoryUpdated>().Should().ContainSingle().Subject;
        @event.CategoryId.Equals(category.Id).Should().BeTrue();
    }

    [Fact]
    public async Task Handle_OnlyIsActiveFalse_DeactivatesWithoutTouchingName()
    {
        var category = Existing();

        var result = await CreateHandler().Handle(Command(category.Id.Value, isActive: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.IsActive.Should().BeFalse();
        result.Value.Category.Name.Value.Should().Be("Software");
        result.Value.Category.UpdatedAt.Should().Be(Later);
        result.Value.PreviousIsActive.Should().BeTrue();
        result.Value.PreviousName.Should().BeNull();

        _categories.CommittedCount.Should().Be(1); // D2: nada se borra — la entrada sigue persistida
    }

    [Fact]
    public async Task Handle_OnlyIsActiveTrue_OnInactive_Reactivates()
    {
        var category = Existing(isActive: false);

        var result = await CreateHandler().Handle(Command(category.Id.Value, isActive: true), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_DeactivateAlreadyInactive_IsIdempotentNoOp()
    {
        var category = Existing(isActive: false);
        var updatedAtBefore = category.UpdatedAt;

        var result = await CreateHandler().Handle(Command(category.Id.Value, isActive: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.UpdatedAt.Should().Be(updatedAtBefore); // sin UpdatedAt nuevo
        _publisher.Published.Should().BeEmpty(); // no-op: sin evento
    }

    [Fact]
    public async Task Handle_OnlyDescription_UpdatesDescription()
    {
        var category = Existing();

        var result = await CreateHandler().Handle(Command(category.Id.Value, description: "Nueva"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.Description!.Value.Should().Be("Nueva");
        result.Value.PreviousDescription.Should().Be("Herramientas");
        result.Value.PreviousName.Should().BeNull();
    }

    [Fact]
    public async Task Handle_EmptyDescription_ClearsDescription()
    {
        // D2: "" limpia la descripción (binding: null = campo ausente, no "vaciar").
        var category = Existing(description: "Herramientas");

        var result = await CreateHandler().Handle(Command(category.Id.Value, description: ""), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.Description.Should().BeNull();
    }

    [Fact]
    public async Task Handle_CombinedPatch_AppliesAllPresentFields()
    {
        var category = Existing();

        // null = campo AUSENTE (binding JSON): description no se toca; "" SÍ limpia (decisión D2).
        var result = await CreateHandler().Handle(
            Command(category.Id.Value, name: "Redes", description: "", isActive: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.Name.Value.Should().Be("Redes");
        result.Value.Category.Description.Should().BeNull(); // "" limpia la descripción
        result.Value.Category.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_UnknownId_ReturnsCategoryNotFound()
    {
        var result = await CreateHandler().Handle(Command(Guid.NewGuid(), name: "X"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.NotFound");
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CrossTenantId_ReturnsIdenticalNotFoundError()
    {
        // US-4 (sin oráculo): id de OTRO tenant ⇒ el MISMO 404 que un id inexistente.
        var otherTenant = TestTaxonomy.Category("Ajena", TestTenants.TenantB);
        _categories.SeedCommitted([otherTenant]);

        var unknown = await CreateHandler().Handle(Command(Guid.NewGuid(), name: "X"), default);
        var crossTenant = await CreateHandler().Handle(Command(otherTenant.Id.Value, name: "X"), default);

        crossTenant.Error.Code.Should().Be(unknown.Error.Code); // "Category.NotFound"
        crossTenant.Error.Description.Should().Be(unknown.Error.Description);
        crossTenant.Error.Code.Should().Be("Category.NotFound");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_RenameToExistingName_ReturnsDuplicateNameAndPersistsNothing()
    {
        var renamed = Existing("Software");
        var other = Existing("Hardware");

        var result = await CreateHandler().Handle(Command(renamed.Id.Value, name: " hardware "), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Category.DuplicateName"); // US-4 → 409
        _uow.CommitCalls.Should().Be(0); // NADA persistido (el renombrado no llegó a commit)
        other.Id.Value.Should().NotBe(renamed.Id.Value);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_RenameToSameName_ExcludingSelf_Succeeds()
    {
        var category = Existing("Software");

        var result = await CreateHandler().Handle(Command(category.Id.Value, name: "Software"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.NameKey.Should().Be("SOFTWARE");
        _uow.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Handle_RenameInactiveCategory_IsAllowed()
    {
        // Regla 1: renombrar una entrada inactiva está permitido.
        var category = Existing("Software", isActive: false);

        var result = await CreateHandler().Handle(Command(category.Id.Value, name: "Obsoleto"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Category.Name.Value.Should().Be("Obsoleto");
        result.Value.Category.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        var result = await new UpdateCategoryCommandHandler(
            _categories, new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Command(Guid.NewGuid(), name: "X"), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
    }
}
