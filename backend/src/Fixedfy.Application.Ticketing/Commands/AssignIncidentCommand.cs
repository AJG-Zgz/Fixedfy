using Fixedfy.Application.Messaging;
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
/// Asignación de una incidencia, MANUAL o ROUND-ROBIN (spec 007, US-2/D3/D7): <c>POST
/// /api/v1/incidents/{id}/assign {assignee-id | auto}</c>. El permiso <c>Incident:Assign</c> lo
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
/// <item><b>Persistencia</b>: commit NORMAL del repositorio (un solo SaveChanges del caso de
/// uso). DECISIÓN DOCUMENTADA (MVP): la exclusividad la arbitra Domain
/// (<c>AlreadyAssigned</c>) + la petición única; un guard condicional
/// <c>WHERE AssignedTo IS NULL</c> sería más fuerte y queda registrado como mejora (el test de
/// concurrencia de asignación NO es obligatorio en 007).</item>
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
    IAgentPoolResolver agentPool,
    IAssignmentCounter assignmentCounter,
    ITenantPermissionReader permissions,
    ITenantContext tenantContext,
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
                return Result.Failure<Incident>(assignable.Error);
            }

            var assigneeIdValue = request.AssigneeId!.Value;
            if (!assignable.Value.Any(candidate => candidate.Value == assigneeIdValue))
            {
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
                return Result.Failure<Incident>(agents.Error);
            }

            if (agents.Value.Count == 0)
            {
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
            return Result.Failure<Incident>(assignResult.Error);
        }

        // Persistencia normal (decisión documentada: Domain + petición única arbitran la
        // exclusividad en MVP; guard WHERE AssignedTo IS NULL registrado como mejora).
        await incidents.SaveChangesAsync(cancellationToken);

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
