using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Tests.Support;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// US-1 (crear incidencia) y reglas 2/3/4 de dominio, a nivel de caso de uso: orden de guardas
/// forma → taxonomía → cuota → contador atómico (con reintentos D1), errores uniformes sin
/// oráculo y aislamiento de tenant.
/// </summary>
public class CreateIncidentTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly InMemoryIncidentRepository _incidents = new();
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly InMemoryPriorityRepository _priorities = new();
    private readonly FakeReferenceCounter _counter = new();
    private readonly FakeQuotaGuard _quota = new(allowed: true);
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeUnitOfWork _uow;

    public CreateIncidentTests()
    {
        // El commit del caso de uso va por el UoW (spec 016, T1): el fake delega en el save del
        // repositorio en memoria (misma simulación de índice único/carreras).
        _uow = new FakeUnitOfWork(_incidents.SaveChangesAsync);
    }

    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid CategoryId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly Guid PriorityId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    // Ids REALES de la taxonomía sembrada (los VOs se generan con Guid aleatorio en Create):
    // los tests de éxito/creación los sobreescriben para apuntar a las filas confirmadas.
    private Guid _categoryId = CategoryId;
    private Guid _priorityId = PriorityId;

    private CreateIncidentCommandHandler CreateHandler() => new(
        _incidents, _categories, _priorities, _counter, _quota, _tenant, _uow, _clock, _publisher);

    private CreateIncidentCommand Command(
        string title = "Impresora atascada",
        string description = "No imprime desde ayer",
        Guid? categoryId = null,
        Guid? priorityId = null) => new(Actor, title, description, categoryId ?? _categoryId, priorityId ?? _priorityId);

    private void SeedActiveTaxonomy()
    {
        var category = TestTaxonomy.Category("Soporte", TestTenants.TenantA);
        var priority = TestTaxonomy.Priority("Alta", 1, TestTenants.TenantA);
        _categories.SeedCommitted([category]);
        _priorities.SeedCommitted([priority]);
        _categoryId = category.Id.Value;
        _priorityId = priority.Id.Value;
    }

    // ------------------------------------------------------------------ Éxito

    [Fact]
    public async Task Handle_ValidCommand_CreatesOpenIncidentWithFirstReference()
    {
        SeedActiveTaxonomy();

        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Reference.Value.Should().Be("INC-000001"); // contador en 0 → primera referencia (D1)
        result.Value.Status.Value.Should().Be("Open"); // regla 1: nace Open (D5)
        result.Value.Title.Value.Should().Be("Impresora atascada");
        result.Value.DescriptionMarkdown.Value.Should().Be("No imprime desde ayer");
        result.Value.CreatedAt.Should().Be(_clock.UtcNow);
        result.Value.CreatedBy.Value.Should().Be(Actor);
        result.Value.OrganizationId.Value.Should().Be(TestTenants.TenantA);

        _incidents.Committed(TestTenants.TenantA).Should().ContainSingle();
        _uow.CommitCalls.Should().Be(1); // commit único del caso de uso
    }

    [Fact]
    public async Task Handle_ValidCommand_ContinuesCounterSequence()
    {
        SeedActiveTaxonomy();
        _counter.SeedLastNumber(OrganizationId.From(TestTenants.TenantA), 7);

        var result = await CreateHandler().Handle(Command(), default);

        result.Value.Reference.Value.Should().Be("INC-000008");
    }

    [Fact]
    public async Task Handle_ValidCommand_PublishesIncidentCreatedEventAfterCommit()
    {
        SeedActiveTaxonomy();

        var result = await CreateHandler().Handle(Command(), default);

        var @event = _publisher.Published.OfType<IncidentCreated>().Should().ContainSingle().Subject;
        @event.IncidentId.Equals(result.Value.Id).Should().BeTrue();
        @event.OrganizationId.Value.Should().Be(TestTenants.TenantA);
        @event.Reference.Value.Should().Be("INC-000001");
        @event.Title.Value.Should().Be("Impresora atascada");
        result.Value.DomainEvents.Should().BeEmpty(); // publicados y limpiados
    }

    [Fact]
    public async Task Handle_ValidCommand_TouchesCounterExactlyOncePerAttempt()
    {
        SeedActiveTaxonomy();

        await CreateHandler().Handle(Command(), default);

        // Guarda 1 lee el contador (referencia provisional, sin incrementar); guarda 4 lo
        // incrementa UNA vez (atómico, D1).
        _counter.GetLastNumberCalls.Should().Be(1);
        _counter.TryIncrementCalls.Should().Be(1);
    }

    // ------------------------------------------------------------------ Taxonomía (D6, uniforme)

    [Fact]
    public async Task Handle_MissingCategory_ReturnsInvalidCategoryWithoutTouchingCounter()
    {
        // Sin taxonomía sembrada: la petición va directa al error uniforme.
        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidCategory");
        _incidents.Committed(TestTenants.TenantA).Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _counter.TryIncrementCalls.Should().Be(0); // regla 4: el contador NO se toca
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CrossTenantCategory_ReturnsSameInvalidCategory()
    {
        // Sin oráculo: una categoría del tenant B es indistinguible de una inexistente (US-1).
        var foreign = TestTaxonomy.Category("Soporte", TestTenants.TenantB);
        _categories.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(Command(categoryId: foreign.Id.Value), default);

        result.Error.Code.Should().Be("Incident.InvalidCategory");
        _incidents.Committed(TestTenants.TenantA).Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_InactiveCategory_ReturnsSameInvalidCategory()
    {
        // D6: inexistente ≡ cross-tenant ≡ inactiva → el MISMO código (sin oráculo).
        var inactive = TestTaxonomy.Category("Soporte", TestTenants.TenantA, isActive: false);
        _categories.SeedCommitted([inactive]);
        _priorities.SeedCommitted([TestTaxonomy.Priority("Alta", 1, TestTenants.TenantA)]);

        var result = await CreateHandler().Handle(Command(categoryId: inactive.Id.Value), default);

        result.Error.Code.Should().Be("Incident.InvalidCategory");
        _incidents.Committed(TestTenants.TenantA).Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_MissingPriority_ReturnsInvalidPriorityWithoutTouchingCounter()
    {
        var category = TestTaxonomy.Category("Soporte", TestTenants.TenantA);
        _categories.SeedCommitted([category]);

        var result = await CreateHandler().Handle(Command(categoryId: category.Id.Value), default);

        result.Error.Code.Should().Be("Incident.InvalidPriority");
        _uow.CommitCalls.Should().Be(0);
        _counter.TryIncrementCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_CrossTenantPriority_ReturnsSameInvalidPriority()
    {
        var category = TestTaxonomy.Category("Soporte", TestTenants.TenantA);
        var foreign = TestTaxonomy.Priority("Alta", 1, TestTenants.TenantB);
        _categories.SeedCommitted([category]);
        _priorities.SeedCommitted([foreign]);

        var result = await CreateHandler().Handle(
            Command(categoryId: category.Id.Value, priorityId: foreign.Id.Value), default);

        result.Error.Code.Should().Be("Incident.InvalidPriority");
    }

    [Fact]
    public async Task Handle_InactivePriority_ReturnsSameInvalidPriority()
    {
        var category = TestTaxonomy.Category("Soporte", TestTenants.TenantA);
        var inactive = TestTaxonomy.Priority("Alta", 1, TestTenants.TenantA, isActive: false);
        _categories.SeedCommitted([category]);
        _priorities.SeedCommitted([inactive]);

        var result = await CreateHandler().Handle(
            Command(categoryId: category.Id.Value, priorityId: inactive.Id.Value), default);

        result.Error.Code.Should().Be("Incident.InvalidPriority");
    }

    // ------------------------------------------------------------------ Cuota (regla 4)

    [Fact]
    public async Task Handle_QuotaDenied_ThrowsQuotaExceededWithoutTouchingCounter()
    {
        SeedActiveTaxonomy();
        var deniedGuard = new FakeQuotaGuard(allowed: false);
        var denied = new CreateIncidentCommandHandler(
            _incidents, _categories, _priorities, _counter, deniedGuard,
            _tenant, _uow, _clock, _publisher);

        var act = () => denied.Handle(Command(), default);

        // Canal existente del puerto IQuotaGuard (AGENTS §6): excepción tipada → Api → 403.
        (await act.Should().ThrowAsync<QuotaExceededException>())
            .Which.Quota.Should().Be("MaxTicketsPerMonth");
        deniedGuard.AllowCreateTicketCalls.Should().ContainSingle().Which.Should().Be(TestTenants.TenantA);
        _counter.TryIncrementCalls.Should().Be(0); // regla 4: cuota ANTES del contador
        _incidents.Committed(TestTenants.TenantA).Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Orden de guardas

    [Fact]
    public async Task Handle_InvalidFormAndInvalidTaxonomy_ReturnsFormErrorFirst()
    {
        // Guarda 1 (forma) antes de la guarda 2 (taxonomía): ni siquiera se consulta la taxonomía.
        var result = await CreateHandler().Handle(Command(title: new string('x', 151)), default);

        result.Error.Code.Should().Be("Incident.InvalidTitle"); // código de Domain (T1)
    }

    [Fact]
    public async Task Handle_TooLongDescription_ReturnsDomainFormError()
    {
        var result = await CreateHandler().Handle(Command(description: new string('x', 10_001)), default);

        result.Error.Code.Should().Be("Incident.InvalidDescription");
        _uow.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Handle_InvalidTaxonomyAndDeniedQuota_ReturnsTaxonomyErrorWithoutThrowing()
    {
        // Guarda 2 (taxonomía) antes de la guarda 3 (cuota): sin categoría no llega a la cuota.
        var denied = new CreateIncidentCommandHandler(
            _incidents, _categories, _priorities, _counter, new FakeQuotaGuard(allowed: false),
            _tenant, _uow, _clock, _publisher);

        var result = await denied.Handle(Command(), default);

        result.Error.Code.Should().Be("Incident.InvalidCategory"); // NO lanza QuotaExceeded
        _quota.AllowCreateTicketCalls.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Reintentos del contador (D1)

    [Fact]
    public async Task Handle_CounterConcurrencyConflictOnce_SucceedsWithNewReference()
    {
        SeedActiveTaxonomy();
        _counter.SeedLastNumber(OrganizationId.From(TestTenants.TenantA), 5);
        _counter.ConflictsBeforeSuccess = 1; // 1er intento en conflicto → 2º resuelve

        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Reference.Value.Should().Be("INC-000006"); // nueva referencia tras reintentar
        _incidents.Committed(TestTenants.TenantA).Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_CounterConcurrencyConflictTwice_SucceedsWithNewReference()
    {
        SeedActiveTaxonomy();
        _counter.SeedLastNumber(OrganizationId.From(TestTenants.TenantA), 5);
        _counter.ConflictsBeforeSuccess = 2;

        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Reference.Value.Should().Be("INC-000006");
    }

    [Fact]
    public async Task Handle_CounterConcurrencyConflictThreeTimes_ReturnsReferenceConflict()
    {
        SeedActiveTaxonomy();
        _counter.ConflictsBeforeSuccess = 3; // agota MaxReferenceAttempts

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.ReferenceConflict"); // Api → 500, señal de bug
        _incidents.Committed(TestTenants.TenantA).Should().BeEmpty();
        _uow.CommitCalls.Should().Be(0);
        _publisher.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ReferenceIndexConflictOnce_RetriesWithNewNumber()
    {
        // Carrera del índice único (OrganizationId, Reference): el 1er save revienta (la
        // transacción, incluido el incremento, se deshace en BD; el fake simula que el ganador
        // avanzó el contador), el reintento produce el número SIGUIENTE.
        SeedActiveTaxonomy();
        _counter.SeedLastNumber(OrganizationId.From(TestTenants.TenantA), 5);
        _incidents.ConflictsToThrow = 1;

        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Reference.Value.Should().Be("INC-000007"); // nueva referencia (nuevo número)
        _counter.TryIncrementCalls.Should().Be(2);
        _incidents.Committed(TestTenants.TenantA).Should().ContainSingle();
        _uow.CommitCalls.Should().Be(2);
    }

    [Fact]
    public async Task Handle_ReferenceIndexConflictThreeTimes_ReturnsReferenceConflict()
    {
        SeedActiveTaxonomy();
        _incidents.ConflictsToThrow = 3;

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.ReferenceConflict");
        _incidents.Committed(TestTenants.TenantA).Should().BeEmpty();
        _publisher.Published.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Contador corrupto (señal de bug)

    [Fact]
    public async Task Handle_CorruptCounterNegative_ReturnsReferenceErrorWithoutPersisting()
    {
        // Guarda 1: el VO Reference.Next rechaza contadores negativos (fila corrupta en BD);
        // el error es de Domain (Reference.*) — Api lo mapeará a 500, señal de bug.
        _counter.SeedLastNumber(OrganizationId.From(TestTenants.TenantA), -1);

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reference.CounterNegative");
        _uow.CommitCalls.Should().Be(0);
        _counter.TryIncrementCalls.Should().Be(0);
        _quota.AllowCreateTicketCalls.Should().BeEmpty(); // la guarda de forma aborta antes de la cuota
    }

    // ------------------------------------------------------------------ Tenant (AGENTS §15)

    [Fact]
    public async Task Handle_MissingTenantContext_ReturnsNoTenantContextError()
    {
        SeedActiveTaxonomy();

        var result = await new CreateIncidentCommandHandler(
            _incidents, _categories, _priorities, _counter, _quota,
            new FakeTenantContext(null), _uow, _clock, _publisher)
            .Handle(Command(), default);

        result.Error.Code.Should().Be("Ticketing.NoTenantContext");
        _uow.CommitCalls.Should().Be(0);
        _counter.TryIncrementCalls.Should().Be(0);
        _quota.AllowCreateTicketCalls.Should().BeEmpty();
    }
}
