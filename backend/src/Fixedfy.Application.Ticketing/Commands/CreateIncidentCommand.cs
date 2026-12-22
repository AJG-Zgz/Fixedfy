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

namespace Fixedfy.Application.Ticketing.Commands;

/// <summary>
/// Creación de una incidencia por un member activo del tenant (spec 006, US-1):
/// <c>POST /api/v1/incidents</c>. El permiso <c>Incident:Create</c> lo aplica la política de la
/// Api (patrón de 003/005; el contexto Ticketing NO referencia a Identity). Devuelve la raíz
/// creada; la Api responde <c>201 Created + Location</c> y compone el cuerpo con el
/// enriquecimiento de <see cref="IIncidentReadEnricher"/> (nombres de taxonomía + email del
/// creador, D6/D8).
/// </summary>
/// <remarks>
/// <para>
/// El <paramref name="TenantId"/> NO viaja en la petición: el handler lo toma SIEMPRE de
/// <see cref="ITenantContext"/> (derivado del JWT, AGENTS §15). <paramref name="ActorId"/> lo
/// aporta la Api desde el token y alimenta la auditoría y <c>CreatedBy</c>.
/// </para>
/// <para>
/// <b>Orden de guardas OBLIGATORIO</b> (plan §2; spec §3 regla 4):
/// <list type="number">
/// <item><b>Forma</b>: <see cref="Incident.Create"/> (VOs de título/descripción/referencia) con
/// una referencia PROVISIONAL generada desde una lectura del contador
/// (<see cref="IReferenceCounter.GetLastNumberAsync"/>, sin incrementarlo); la instancia se
/// descarta (sus eventos nunca se publican). Errores: <c>Incident.InvalidTitle</c>/
/// <c>InvalidDescription</c>/<c>InvalidReference</c> (Domain) — Api → 400.</item>
/// <item><b>Taxonomía</b> (D6): categoría y prioridad existentes, ACTIVAS y del propio tenant
/// vía los repos de 005; inexistente ≡ cross-tenant ≡ inactiva →
/// <see cref="IncidentErrors.InvalidCategory"/>/<see cref="IncidentErrors.InvalidPriority"/>
/// (UNIFORME, sin oráculo) — Api → 422.</item>
/// <item><b>Cuota</b> (regla 4: ANTES de tocar el contador): <see cref="IQuotaGuard.AllowCreateTicket"/>
/// → <see langword="false"/> lanza <see cref="QuotaExceededException"/> (canal existente del
/// puerto; Api → 403 <c>QuotaExceeded</c>, sin consumir contador ni crear nada).</item>
/// <item><b>Contador atómico + insert</b> (D1): <see cref="IReferenceCounter.TryIncrementAsync"/>,
/// <see cref="Reference.Next"/>, <see cref="Incident.Create"/>, <see cref="IIncidentRepository.AddAsync"/>
/// y commit único del caso de uso vía <see cref="IUnitOfWork.CommitAsync"/> (spec 016, D2). El
/// incremento del contador abre la transacción ambiente del contexto compartido y el commit del
/// UoW la confirma: contador e insert van JUNTOS. Si el commit detecta la carrera del índice
/// único (<see cref="ReferenceConflictException"/>) o el incremento reporta conflicto de
/// concurrencia, SE REINTENTA hasta <see cref="MaxReferenceAttempts"/> veces; agotados, devuelve
/// <see cref="IncidentErrors.ReferenceConflict"/> (Api → 500, señal de bug).</item>
/// </list>
/// El evento <see cref="IncidentCreated"/> se publica tras el commit (patrón de 003/005).
/// </para>
/// </remarks>
public sealed record CreateIncidentCommand(
    Guid ActorId,
    string Title,
    string DescriptionMarkdown,
    Guid CategoryId,
    Guid PriorityId) : ICommand<Result<Incident>>;

public sealed class CreateIncidentCommandValidator : AbstractValidator<CreateIncidentCommand>
{
    public CreateIncidentCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        // Forma (primera línea; las invariantes finas las re-valida el VO en Domain).
        RuleFor(x => x.Title)
            .NotEmpty()
            .MaximumLength(IncidentTitle.MaxLength);

        // Markdown libre (D2): sin validación de sintaxis, solo forma (1..10.000).
        RuleFor(x => x.DescriptionMarkdown)
            .NotEmpty()
            .MaximumLength(IncidentDescription.MaxLength);

        // Ids de taxonomía y actor: no vacíos (la existencia/estado/tenant la valida el handler).
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.PriorityId).NotEmpty();
    }
}

public sealed class CreateIncidentCommandHandler(
    IIncidentRepository incidents,
    ICategoryRepository categories,
    IPriorityRepository priorities,
    IReferenceCounter referenceCounter,
    IQuotaGuard quotaGuard,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<CreateIncidentCommand, Result<Incident>>
{
    /// <summary>
    /// Máximo de intentos del par incremento+insert (D1/US-1: reintento máx. 3 ante conflicto del
    /// índice único). Agotados los 3, el handler devuelve
    /// <see cref="IncidentErrors.ReferenceConflict"/> — nunca un bucle infinito.
    /// </summary>
    public const int MaxReferenceAttempts = 3;

    public async Task<Result<Incident>> Handle(CreateIncidentCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<Incident>(IncidentErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);
        var categoryId = CategoryId.From(request.CategoryId);
        var priorityId = PriorityId.From(request.PriorityId);
        var actorId = ActorId.From(request.ActorId);

        // Guarda 1 — forma (VOs vía Incident.Create; errores Incident.Invalid* de Domain).
        // La referencia provisional viene de una LECTURA del contador (sin incrementarlo):
        // cualquier valor con forma válida sirve para validar título/descripción; la instancia
        // se descarta y sus eventos NUNCA se publican. Si el contador estuviera corrupto
        // (negativo/desbordado) el error es de forma del número (Reference.*) — señal de bug.
        var lastNumber = await referenceCounter.GetLastNumberAsync(organizationId, cancellationToken);
        var provisional = Reference.Next(lastNumber);
        if (provisional.IsFailure)
        {
            return Result.Failure<Incident>(provisional.Error);
        }

        var formResult = Incident.Create(
            organizationId, provisional.Value.Value, request.Title, request.DescriptionMarkdown,
            categoryId, priorityId, actorId, clock);
        if (formResult.IsFailure)
        {
            return Result.Failure<Incident>(formResult.Error);
        }

        // Guarda 2 — taxonomía (D6): existente + activa + del propio tenant; UNIFORME sin oráculo:
        // inexistente ≡ cross-tenant (GetAsync devuelve null) ≡ inactiva → mismo error.
        var category = await categories.GetAsync(categoryId, organizationId, cancellationToken);
        if (category is null || !category.IsActive)
        {
            return Result.Failure<Incident>(IncidentErrors.InvalidCategory);
        }

        var priority = await priorities.GetAsync(priorityId, organizationId, cancellationToken);
        if (priority is null || !priority.IsActive)
        {
            return Result.Failure<Incident>(IncidentErrors.InvalidPriority);
        }

        // Guarda 3 — cuota (regla 4: ANTES de tocar el contador; sin consumo si falla lo anterior).
        if (!quotaGuard.AllowCreateTicket(tenantId))
        {
            throw new QuotaExceededException(tenantId, "MaxTicketsPerMonth");
        }

        // Guarda 4 — contador atómico + insert (misma transacción; reintento máx. 3, D1/US-1).
        for (var attempt = 1; attempt <= MaxReferenceAttempts; attempt++)
        {
            var incremented = await referenceCounter.TryIncrementAsync(organizationId, cancellationToken);
            if (incremented is null)
            {
                continue; // conflicto de concurrencia del contador: reintento releyendo/incrementando
            }

            // Contrato del puerto: el valor devuelto es el número RESERVADO para esta creación
            // (nuevo LastNumber); Domain genera la referencia desde el ÚLTIMO número emitido
            // (Next suma 1), así que la base es el reservado menos 1 (1º incidente: Next(0)).
            var next = Reference.Next(incremented.Value - 1);
            if (next.IsFailure)
            {
                return Result.Failure<Incident>(next.Error); // contador corrupto (Reference.*) — bug
            }

            var createResult = Incident.Create(
                organizationId, next.Value.Value, request.Title, request.DescriptionMarkdown,
                categoryId, priorityId, actorId, clock);
            if (createResult.IsFailure)
            {
                return Result.Failure<Incident>(createResult.Error);
            }

            var incident = createResult.Value;

            await incidents.AddAsync(incident, cancellationToken);
            try
            {
                // Commit único del caso de uso (spec 016, D2): vacía el contexto compartido y
                // confirma la transacción ambiente abierta por el incremento del contador.
                // Ante violación del índice único (OrganizationId, Reference): la transacción
                // completa (incluido el incremento) se deshizo; reintento con un NUEVO número.
                await unitOfWork.CommitAsync(cancellationToken);
            }
            catch (ReferenceConflictException)
            {
                continue;
            }

            await PublishDomainEventsAsync(incident, cancellationToken);

            return Result.Success(incident);
        }

        // El árbitro no resolvió en 3 intentos: señal de bug (Api → 500 con código estable).
        return Result.Failure<Incident>(IncidentErrors.ReferenceConflict);
    }

    private async Task PublishDomainEventsAsync(Incident incident, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in incident.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        incident.ClearDomainEvents();
    }
}
