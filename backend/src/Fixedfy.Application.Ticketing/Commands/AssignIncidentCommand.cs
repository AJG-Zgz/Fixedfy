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
/// Asignación de una incidencia, MANUAL o ROUND-ROBIN (spec 007, US-2/D3/D7; guard de
/// concurrencia spec 017/BE-INTEG-01): <c>POST /api/v1/incidents/{id}/assign
/// &#123;assignee-id | auto&#125;</c>. El permiso <c>Incident:Assign</c> lo
/// aplica la política de Api como primera barrera (T4) y este handler como segunda (AGENTS §14:
/// la autorización se re-valida en el Command).
/// </summary>
/// <remarks>
/// <para>
/// <b>Orden de guardas OBLIGATORIO</b>:
/// <list type="number">
/// <item><b>404 uniforme</b>: carga tenant-scoped — inexistente ≡ cross-tenant →
/// <see cref="IncidentErrors.NotFound"/> (sin oráculo, US-2).</item>
/// <item><b>Permiso</b> (<c>Incident:Assign</c> por BD por petición, vía
/// <see cref="ITenantPermissionReader"/>) → sin él, 403 <see cref="IncidentErrors.AssignForbidden"/>
/// (un Reporter jamás asigna; self-assignment de un Agent entra por su permiso).</item>
/// <item><b>Ya asignada (D7)</b>: si <see cref="Incident.AssignedTo"/> ya tiene valor, el handler
/// invoca Domain DIRECTAMENTE (validando la forma del assignee con el actor) para que la FUENTE
/// del error sea el invariante de Domain: propaga <c>Incident.AlreadyAssigned</c> (T4 → 409).
/// Con esto el 409 tiene precedencia determinista sobre el 422 de membresía.</item>
/// <item><b>Manual</b>: el assignee debe estar en el pool EXTENDIDO
/// (<see cref="IAgentPoolResolver.GetAssignableUsersAsync"/> — Agent o TenantAdmin ACTIVO del
/// propio tenant; self-assignment permitido); fuera del pool (Reporter, inactivo, ajeno, Guid
/// vacío) → 422 UNIFORME <see cref="IncidentErrors.InvalidAssignee"/> (sin oráculo de
/// membresía), ANTES de invocar Domain; Domain re-valida la forma como invariante.</item>
/// <item><b>Auto (round-robin, D3)</b>: pool = SOLO Agents activos
/// (<see cref="IAgentPoolResolver.GetActiveAgentsAsync"/>); vacío → 422
/// <see cref="IncidentErrors.EmptyAgentPool"/> ANTES de consumir índice (un consumo sin
/// asignación posible desincronizaría la rotación). Índice = contador atómico
/// <see cref="IAssignmentCounter.NextAsync"/> por <c>(org, categoryId)</c>
/// <c>mod</c> tamaño del pool → asignado.</item>
/// <item><b>Domain</b>: <see cref="Incident.Assign"/> (forma + exclusividad + evento
/// <c>IncidentAssigned</c>).</item>
/// <item><b>Persistencia CON GUARD (spec 017, BE-INTEG-01)</b>: commit condicional
/// <c>UPDATE … WHERE Id AND OrganizationId AND AssignedTo IS NULL</c> — el patrón probado del
/// status guard de 007. La exclusividad queda arbitrada por la BASE DE DATOS: la perdedora de
/// una carrera paralela afecta 0 filas → el MISMO 409
/// <see cref="IncidentErrors.ConcurrentAssignment"/> (código <c>Incident.AlreadyAssigned</c>,
/// D7), sin estado corrupto y SIN publicar eventos (nada ocurrió). Esto sustituye la decisión
/// MVP de 007 (Domain + petición única), que quedaba registrada como mejora. Todo el bloque de
/// persistencia corre DENTRO de la transacción explícita del caso de uso (spec 016, D2/US-3:
/// <see cref="IUnitOfWork.BeginTransactionAsync"/> + scope): el índice consumido por el
/// round-robin y la asignación persistida comparten transacción — el commit es
/// <see cref="ITransactionScope.CommitAsync"/> y cualquier fallo posterior al inicio deshace el
/// consumo con <see cref="ITransactionScope.RollbackAsync"/> (la rotación jamás queda
/// desincronizada).</item>
/// </list>
/// </para>
/// <para>
/// El <paramref name="TenantId"/> y el <paramref name="ActorId"/> NUNCA viajan en la petición del
/// cliente (AGENTS §15). El evento <see cref="Fixedfy.Domain.Ticketing.Events.IncidentAssigned"/>
/// se publica tras el commit (patrón de 003/005/006).
/// </para>
/// </remarks>
public sealed record AssignIncidentCommand(Guid ActorId, Guid IncidentId, Guid? AssigneeId, bool Auto)
    : ICommand<Result<Incident>>;

public sealed class AssignIncidentCommandValidator : AbstractValidator<AssignIncidentCommand>
{
    public AssignIncidentCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();

        // XOR (US-2): exactamente UNA de {auto, assignee-id}. Con auto=true el assignee-id debe
        // ser null (el round-robin lo elige); con auto=false debe estar presente (NotEmpty) — un
        // Guid.Empty presente pasa la forma y falla en la validación de membresía/Domain (422).
        RuleFor(x => x)
            .Must(request => request.Auto != (request.AssigneeId is not null))
            .WithMessage("Exactly one of Auto or AssigneeId must be provided");
    }
}

public sealed class AssignIncidentCommandHandler(
    IIncidentRepository incidents,
    IIncidentAssigneeGuard assigneeGuard,
    IAgentPoolResolver agentPool,
    IAssignmentCounter assignmentCounter,
    ITenantPermissionReader permissions,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<AssignIncidentCommand, Result<Incident>>
{
    public async Task<Result<Incident>> Handle(AssignIncidentCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<Incident>(IncidentErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);
        var actorId = ActorId.From(request.ActorId);

        // Guarda 1 — 404 uniforme (inexistente ≡ cross-tenant, sin oráculo).
        var incident = await incidents.GetAsync(
            IncidentId.From(request.IncidentId), organizationId, cancellationToken);
        if (incident is null)
        {
            return Result.Failure<Incident>(IncidentErrors.NotFound);
        }

        // Guarda 2 — permiso Incident:Assign por BD por petición (segunda barrera; T4 → 403).
        if (!await permissions.HasPermissionAsync(request.ActorId, tenantId, IncidentPermissions.Assign, cancellationToken))
        {
            return Result.Failure<Incident>(IncidentErrors.AssignForbidden);
        }

        // Guarda 3 — ya asignada (D7): Domain es la FUENTE del error; se invoca directamente para
        // que el 409 AlreadyAssigned tenga precedencia determinista sobre el 422 de membresía.
        if (incident.AssignedTo is not null)
        {
            var alreadyResult = incident.Assign(
                ActorId.From(request.AssigneeId ?? request.ActorId), actorId, clock);
            return alreadyResult.IsFailure
                ? Result.Failure<Incident>(alreadyResult.Error)
                : Result.Success(incident); // inalcanzable en la práctica (AssignedTo ≠ null ⇒ Domain falla)
        }

        // Guardas 4 y 5 — transacción EXPLÍCITA del caso de uso (spec 016, D2/US-3): el scope
        // delimita la ventana y todo lo que persista dentro (el índice del round-robin, el
        // update condicional del guard) comparte ESA transacción; el commit singular es el del
        // scope. Fallos posteriores al Begin ⇒ rollback explícito (determinista; el dispose de
        // un scope no consumido también deshace, jamás confirma — D2).
        await using var scope = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Guarda 4 — asignación manual o round-robin.
        ActorId assigneeId;
        if (!request.Auto)
        {
            // Manual: el assignee debe ser Agent o TenantAdmin ACTIVO del PROPIO tenant
            // (pool extendido). Reporter/inactivo/ajeno/Guid vacío ⇒ fuera del pool ⇒ el MISMO
            // 422 uniforme, sin oráculo de membresía.
            var assignable = await agentPool.GetAssignableUsersAsync(tenantId, cancellationToken);
            if (assignable.IsFailure)
            {
                await scope.RollbackAsync(cancellationToken);
                return Result.Failure<Incident>(assignable.Error);
            }

            var assigneeIdValue = request.AssigneeId!.Value;
            if (!assignable.Value.Any(candidate => candidate.Value == assigneeIdValue))
            {
                await scope.RollbackAsync(cancellationToken);
                return Result.Failure<Incident>(IncidentErrors.InvalidAssignee);
            }

            assigneeId = ActorId.From(assigneeIdValue);
        }
        else
        {
            // Auto (D3): pool = SOLO Agents activos. Vacío ⇒ 422 ANTES de consumir índice.
            var agents = await agentPool.GetActiveAgentsAsync(tenantId, cancellationToken);
            if (agents.IsFailure)
            {
                await scope.RollbackAsync(cancellationToken);
                return Result.Failure<Incident>(agents.Error);
            }

            if (agents.Value.Count == 0)
            {
                await scope.RollbackAsync(cancellationToken);
                return Result.Failure<Incident>(IncidentErrors.EmptyAgentPool);
            }

            var index = await assignmentCounter.NextAsync(
                tenantId, incident.CategoryId.Value, agents.Value.Count, cancellationToken);
            assigneeId = agents.Value[index % agents.Value.Count];
        }

        // Guarda 5 — invariante en Domain (forma + exclusividad + evento IncidentAssigned).
        var assignResult = incident.Assign(assigneeId, actorId, clock);
        if (assignResult.IsFailure)
        {
            await scope.RollbackAsync(cancellationToken);
            return Result.Failure<Incident>(assignResult.Error);
        }

        // Persistencia CON GUARD (spec 017, BE-INTEG-01): UPDATE condicional … WHERE AssignedTo
        // IS NULL, DENTRO de la transacción del scope. 0 filas ⇒ la perdedora de una carrera
        // paralela: MISMO 409 AlreadyAssigned, sin estado corrupto, sin publicar eventos (nada
        // ocurrió — patrón del status guard) y con el consumo del índice DESHECHO por el
        // rollback (la rotación no se desincroniza).
        var saved = await assigneeGuard.SaveWithAssigneeGuardAsync(incident, cancellationToken);
        if (!saved)
        {
            await scope.RollbackAsync(cancellationToken);
            incident.ClearDomainEvents(); // higiene: los eventos de la asignación no aplicada no viajan
            return Result.Failure<Incident>(IncidentErrors.ConcurrentAssignment);
        }

        // Commit único del caso de uso (spec 016, D2): índice del round-robin + asignación se
        // confirman JUNTOS.
        await scope.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(incident, cancellationToken);

        return Result.Success(incident);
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
