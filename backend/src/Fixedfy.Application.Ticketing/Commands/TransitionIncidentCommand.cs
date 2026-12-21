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
/// Transición de estado de una incidencia (spec 007, US-1): <c>POST
/// /api/v1/incidents/{id}/transition {to}</c>. El permiso <c>Incident:Transition</c> lo evalúa la
/// política de Api como primera barrera (T4); la MATRIZ DE ROLES D2 la aplica ESTE handler como
/// segunda barrera — DECISIÓN RATIFICADA: el rol efectivo llega del snapshot de membership de 003
/// vía <see cref="ITenantRoleReader"/> y, antes de invocar Domain, el handler codifica los flags
/// de perfil (<c>canConfirmClose</c>/<c>canReopen</c>) que Domain consume (T1):
/// <list type="bullet">
/// <item>Agent/TenantAdmin → ambos flags <c>true</c>: rige SOLO la máquina D5 (Domain).</item>
/// <item>Reporter → SOLO la arista pedida se activa, y solo si es una de las dos declaradas a D2
/// (<c>Resolved→Closed</c> ⇒ <c>(true,false)</c>; <c>Resolved→Open</c> ⇒ <c>(false,true)</c>).
/// Cualquier otra arista → 403 <see cref="IncidentErrors.TransitionForbidden"/> SIN invocar Domain
/// (Domain no puede producir 403 por diseño: no conoce roles; sigue siendo la barrera
/// fail-closed posterior).</item>
/// <item>Rol ausente/desconocido (sin membership activa, org inactiva) → el mismo 403
/// (fail-closed: la autorización jamás se deriva de un valor no confiable, AGENTS §15).</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// <b>404 uniforme (US-1, sin oráculo)</b>: id inexistente y de OTRO tenant devuelven el MISMO
/// error <see cref="IncidentErrors.NotFound"/> — <see cref="IIncidentRepository.GetAsync"/> es
/// ciego a filas cross-tenant. El orden de guardas es: tenant → forma del target → 404 → matriz
/// de roles → Domain → guard.
/// </para>
/// <para>
/// <b>Conflicto paralelo (US-1)</b>: el persistido es CONDICIONAL
/// (<see cref="IIncidentStatusGuard.SaveWithStatusGuardAsync"/> con <c>expectedFrom</c> = estado
/// leído; patrón 004/006 <c>UPDATE … WHERE status = @from</c>). El perdedor recibe el MISMO 409
/// <c>Incident.InvalidTransition</c> que la máquina (<see cref="IncidentErrors.ConcurrentTransition"/>)
/// y NO publica eventos (nada ocurrió).
/// </para>
/// <para>
/// El <paramref name="TenantId"/> (via <see cref="ITenantContext"/>) y el <paramref name="ActorId"/>
/// (Api, desde el token) NUNCA viajan en la petición del cliente (AGENTS §15).
/// </para>
/// <para>
/// El resultado es <see cref="IncidentTransitioned"/> (agregado mutado + estado de origen): la Api
/// (T4) compone el cuerpo 200 con el enriquecimiento habitual y la auditoría (pipeline
/// <c>IncidentAuditingBehavior</c>) arma el diff <c>{from,to}</c> con ambos datos.
/// </para>
/// </remarks>
public sealed record TransitionIncidentCommand(Guid ActorId, Guid IncidentId, string TargetStatus)
    : ICommand<Result<IncidentTransitioned>>;

/// <summary>
/// Resultado de una transición aplicada: el agregado YA mutado (nuevo estado + <c>UpdatedAt</c>)
/// y el estado de ORIGEN (<see cref="IncidentStatus.Value"/>, p. ej. <c>"Open"</c>). El par
/// alimenta el diff de auditoría <c>{from,to}</c> (spec §10/§3 D4: el timeline lo proyecta) y da
/// a la Api todo lo necesario para el cuerpo 200.
/// </summary>
public sealed record IncidentTransitioned(Incident Incident, string From);

/// <summary>
/// Mapeo kebab-case ↔ VO de presentación (spec §5: <c>open|in-progress|resolved|closed</c> en
/// API, <see cref="IncidentStatus.Value"/> en VO). Vive en Application — y NO en Domain — porque
/// es mapeo de presentación del contrato HTTP (spec §3: ajeno al VO). Exacto y fail-closed:
/// cualquier otro valor (incluida la forma PascalCase) no parsea.
/// </summary>
public static class IncidentStatusParser
{
    public const string Open = "open";
    public const string InProgress = "in-progress";
    public const string Resolved = "resolved";
    public const string Closed = "closed";

    /// <summary>Valores kebab del contrato (base del validador y del ejemplo OpenAPI de T4).</summary>
    public static readonly IReadOnlyList<string> KnownValues = [Open, InProgress, Resolved, Closed];

    /// <summary>
    /// Parseo EXACTO del valor kebab (ordinal). <see langword="false"/> ⇒ desconocido
    /// (fail-closed; el VO no se instancia nunca con valores fuera del catálogo).
    /// </summary>
    public static bool TryParse(string? value, out IncidentStatus? status)
    {
        switch (value)
        {
            case Open: status = IncidentStatus.Open; return true;
            case InProgress: status = IncidentStatus.InProgress; return true;
            case Resolved: status = IncidentStatus.Resolved; return true;
            case Closed: status = IncidentStatus.Closed; return true;
            default: status = null; return false;
        }
    }
}

public sealed class TransitionIncidentCommandValidator : AbstractValidator<TransitionIncidentCommand>
{
    public TransitionIncidentCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();

        // Forma del target (primera línea; el handler re-parsea como defensa fail-closed).
        RuleFor(x => x.TargetStatus)
            .NotEmpty()
            .Must(status => IncidentStatusParser.TryParse(status, out _))
            .WithMessage("TargetStatus must be one of: open, in-progress, resolved, closed");
    }
}

public sealed class TransitionIncidentCommandHandler(
    IIncidentRepository incidents,
    IIncidentStatusGuard statusGuard,
    ITenantRoleReader roles,
    ITenantContext tenantContext,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<TransitionIncidentCommand, Result<IncidentTransitioned>>
{
    public async Task<Result<IncidentTransitioned>> Handle(TransitionIncidentCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<IncidentTransitioned>(IncidentErrors.NoTenantContext);
        }

        // Guarda 1 — forma del target (el validador FluentValidation ya la aplicó → 400; el
        // re-parseo es defensa en profundidad fail-closed).
        if (!IncidentStatusParser.TryParse(request.TargetStatus, out var target) || target is null)
        {
            return Result.Failure<IncidentTransitioned>(IncidentErrors.InvalidTargetStatus);
        }

        var organizationId = OrganizationId.From(tenantId);
        var actorId = ActorId.From(request.ActorId);

        // Guarda 2 — 404 uniforme: inexistente ≡ cross-tenant (sin oráculo, US-1).
        var incident = await incidents.GetAsync(
            IncidentId.From(request.IncidentId), organizationId, cancellationToken);
        if (incident is null)
        {
            return Result.Failure<IncidentTransitioned>(IncidentErrors.NotFound);
        }

        // Guarda 3 — matriz de roles D2 (ratificada): Application resuelve el perfil ANTES de
        // Domain; Domain no conoce roles y recibe los flags ya codificados (T1).
        var role = await roles.GetEffectiveRoleAsync(request.ActorId, tenantId, cancellationToken);
        bool canConfirmClose;
        bool canReopen;
        if (role is TenantRoles.Agent or TenantRoles.TenantAdmin)
        {
            // Perfil completo: rige SOLO la máquina D5 (todas las aristas válidas).
            canConfirmClose = true;
            canReopen = true;
        }
        else if (
            role == TenantRoles.Reporter
            && incident.Status == IncidentStatus.Resolved
            && (target == IncidentStatus.Closed || target == IncidentStatus.Open))
        {
            // Reporter: SOLO la arista pedida se activa (codificación por petición, T1 D2).
            canConfirmClose = target == IncidentStatus.Closed; // confirmar cierre
            canReopen = target == IncidentStatus.Open;         // reabrir
        }
        else
        {
            // Reporter sobre arista de operador, rol ausente o desconocido → 403 (US-1/D2).
            // Domain NO se invoca: no puede producir 403 por diseño (barrera posterior fail-closed).
            return Result.Failure<IncidentTransitioned>(IncidentErrors.TransitionForbidden);
        }

        // Guarda 4 — máquina D5 en Domain (segunda barrera fail-closed): aristas inválidas,
        // Closed terminal y auto-transiciones → Incident.InvalidTransition (T4 → 409).
        var from = incident.Status;
        var transition = incident.TransitionTo(target, canConfirmClose, canReopen, actorId, clock);
        if (transition.IsFailure)
        {
            return Result.Failure<IncidentTransitioned>(transition.Error);
        }

        // Guarda 5 — persistencia condicional (US-1, patrón 004/006): 0 filas ⇒ la perdedora de
        // una carrera paralela; MISMO código 409 que la máquina, sin estado corrupto y sin
        // publicar eventos (nada ocurrió).
        var saved = await statusGuard.SaveWithStatusGuardAsync(incident, from, cancellationToken);
        if (!saved)
        {
            incident.ClearDomainEvents(); // higiene: los eventos de la transición no aplicada no viajan
            return Result.Failure<IncidentTransitioned>(IncidentErrors.ConcurrentTransition);
        }

        await PublishDomainEventsAsync(incident, cancellationToken);

        return Result.Success(new IncidentTransitioned(incident, from.Value));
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
