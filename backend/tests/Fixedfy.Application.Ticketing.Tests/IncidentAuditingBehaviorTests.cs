using Fixedfy.Application.Ticketing.Behaviors;
using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Application.Ticketing.Tests.Support;
using FluentAssertions;
using Xunit;
using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Auditoría transversal de incidencias (spec 006, §8/§9): réplica del patrón del behavior de
/// taxonomía de 005 — acciones canónicas IncidentCreated/IncidentCreateFailed, diff solo con
/// referencia/título/ids (SIN descripción Markdown ni PII/emails), lecturas sin auditoría.
/// </summary>
public class IncidentAuditingBehaviorTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid CategoryId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly Guid PriorityId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    private readonly FixedClock _clock = new(Now);
    private readonly FakeTenantContext _tenant = new(TestTenants.TenantA);
    private readonly RecordingIncidentAuditLogger _audit = new();

    private IncidentAuditingBehavior<TRequest, TResponse> Behavior<TRequest, TResponse>()
        where TRequest : notnull =>
        new(_audit, _tenant, _clock);

    [Fact]
    public async Task Handle_CreateSucceeded_WritesIncidentCreatedAuditWithIdAndDiff()
    {
        var category = TestTaxonomy.Category("Soporte", TestTenants.TenantA);
        var priority = TestTaxonomy.Priority("Alta", 1, TestTenants.TenantA);
        var categories = new InMemoryCategoryRepository();
        var priorities = new InMemoryPriorityRepository();
        categories.SeedCommitted([category]);
        priorities.SeedCommitted([priority]);

        var incidents = new InMemoryIncidentRepository();
        var uow = new FakeUnitOfWork(incidents.SaveChangesAsync); // commit por el UoW (spec 016, T1)
        var handler = new CreateIncidentCommandHandler(
            incidents, categories, priorities,
            new FakeReferenceCounter(), new FakeQuotaGuard(allowed: true), _tenant, uow, _clock, new RecordingPublisher());
        var command = new CreateIncidentCommand(Actor, "Impresora atascada", "No imprime", category.Id.Value, priority.Id.Value);
        var response = await handler.Handle(command, default);

        await Behavior<CreateIncidentCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Incident>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentCreated");
        entry.Entity.Should().Be("Incident");
        entry.EntityId.Should().Be(response.Value.Id.Value.ToString());
        entry.TenantId.Should().Be(TestTenants.TenantA);
        entry.ActorId.Should().Be(Actor);
        entry.OccurredAt.Should().Be(Now);
        entry.Diff.Should().Contain("INC-000001");   // referencia (sin PII)
        entry.Diff.Should().Contain("Impresora atascada"); // título acotado por el VO
        entry.Diff.Should().NotContain("No imprime");      // SIN descripción (contenido libre del usuario)
    }

    [Fact]
    public async Task Handle_CreateFailed_WritesFailedAuditWithReason()
    {
        // Fallo de taxonomía (sin sembrar): respuesta fallida → IncidentCreateFailed forense.
        var incidents = new InMemoryIncidentRepository();
        var uow = new FakeUnitOfWork(incidents.SaveChangesAsync); // commit por el UoW (spec 016, T1)
        var handler = new CreateIncidentCommandHandler(
            incidents, new InMemoryCategoryRepository(), new InMemoryPriorityRepository(),
            new FakeReferenceCounter(), new FakeQuotaGuard(allowed: true), _tenant, uow, _clock, new RecordingPublisher());
        var command = new CreateIncidentCommand(Actor, "Impresora atascada", "No imprime", CategoryId, PriorityId);
        var response = await handler.Handle(command, default);

        await Behavior<CreateIncidentCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Incident>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentCreateFailed");
        entry.EntityId.Should().BeNull(); // no se creó nada
        entry.Diff.Should().Contain("Incident.InvalidCategory"); // failureReason forense
        entry.Diff.Should().Contain("\"titleLength\":18"); // BE-AUD-01: longitud, jamás el texto
        entry.Diff.Should().NotContain("Impresora atascada"); // SIN texto libre del usuario
        entry.Diff.Should().NotContain("INC-"); // sin referencia (no se emitió ninguna)
    }

    /// <summary>BE-AUD-01 (017): el diff del intento fallido de creación JAMÁS porta el texto
    /// libre del usuario (ni su descripción ni su título — solo longitudes/ids/código).</summary>
    [Fact]
    public async Task Handle_CreateFailed_NeverCarriesUserFreeTextInDiff()
    {
        const string freeTitle = "TEXTO-LIBRE-<script>alert(1)</script>-SECRETO";
        const string freeDescription = "DESCRIPCION-PRIVADA-CON-DATOS-SENSIBLES";

        var incidents = new InMemoryIncidentRepository();
        var uow = new FakeUnitOfWork(incidents.SaveChangesAsync); // commit por el UoW (spec 016, T1)
        var handler = new CreateIncidentCommandHandler(
            incidents, new InMemoryCategoryRepository(), new InMemoryPriorityRepository(),
            new FakeReferenceCounter(), new FakeQuotaGuard(allowed: true), _tenant, uow, _clock, new RecordingPublisher());
        var command = new CreateIncidentCommand(Actor, freeTitle, freeDescription, CategoryId, PriorityId);
        var response = await handler.Handle(command, default);

        await Behavior<CreateIncidentCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Incident>>()
            .Handle(command, () => Task.FromResult(response), default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("IncidentCreateFailed");
        Assert.NotNull(entry.Diff);
        Assert.DoesNotContain(freeTitle, entry.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain(freeDescription, entry.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("TEXTO-LIBRE", entry.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("DESCRIPCION-PRIVADA", entry.Diff, StringComparison.Ordinal);
        Assert.Contains("\"titleLength\"", entry.Diff, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Handle_ListQuery_WritesNoAudit()
    {
        var query = new ListIncidentsQuery(Actor);
        var response = Fixedfy.Domain.Common.Result<IncidentPage>.Success(new IncidentPage([], 1, 20, 0));

        await Behavior<ListIncidentsQuery, Fixedfy.Domain.Common.Result<IncidentPage>>()
            .Handle(query, () => Task.FromResult(response), default);

        _audit.Entries.Should().BeEmpty(); // lecturas sin auditoría (§9, patrón de 005)
    }

    [Fact]
    public async Task Handle_GetQuery_WritesNoAudit()
    {
        var query = new GetIncidentQuery(Actor, Guid.NewGuid());
        var response = Fixedfy.Domain.Common.Result<IncidentDetail>.Success(new IncidentDetail(
            Guid.NewGuid(), "INC-000001", "Título", "Descripción", "Open",
            CategoryId, "Soporte", PriorityId, "Alta",
            null, null, null, [], [], [], Actor, "reporter@fixedfy.test", Now, null));

        await Behavior<GetIncidentQuery, Fixedfy.Domain.Common.Result<IncidentDetail>>()
            .Handle(query, () => Task.FromResult(response), default);

        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_NonIncidentRequest_WritesNoAudit()
    {
        // El behavior solo describe comandos de incidencias: el resto del pipeline (taxonomía,
        // identity, …) queda gestionado por SUS behaviors (T2 de 005 sin tocar).
        var command = new CreateCategoryCommand(Actor, "Software", null);
        var response = Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Category>.Success(
            TestTaxonomy.Category("Software"));

        await Behavior<CreateCategoryCommand, Fixedfy.Domain.Common.Result<Fixedfy.Domain.Ticketing.Category>>()
            .Handle(command, () => Task.FromResult(response), default);

        _audit.Entries.Should().BeEmpty();
    }
}
