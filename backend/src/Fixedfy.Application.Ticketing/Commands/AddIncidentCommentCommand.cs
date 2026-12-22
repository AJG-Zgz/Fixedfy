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
/// Comentario en la conversación de una incidencia, público o interno (spec 007, US-3/D8/D9):
/// <c>POST /api/v1/incidents/{id}/comments {body, is-internal?}</c>. El permiso
/// <c>Incident:Comment</c> lo aplica la política de Api (primera barrera); la marca
/// <c>is-internal</c> exige ADEMÁS <c>Incident:CommentInternal</c> y este handler la re-valida
/// (segunda barrera, D9: semántica de PERMISO, no de forma → 403).
/// </summary>
/// <remarks>
/// <para>
/// <b>Orden de guardas</b>: tenant → 404 uniforme (inexistente ≡ cross-tenant, US-3) → permiso
/// interno (D9, solo si <see cref="AddIncidentCommentCommand.IsInternal"/>) → Domain
/// (<see cref="Incident.AddComment"/>: D8 bloquea comentarios en <c>Closed</c> con el MISMO código
/// <c>Incident.InvalidTransition</c> → 409; la forma del cuerpo la valida el VO
/// <see cref="CommentBody"/> y PROPAGA sus errores <c>CommentBody.Empty</c>/<c>CommentBody.TooLong</c>
/// → 400) → commit del caso de uso vía <see cref="IUnitOfWork.CommitAsync"/> (spec 016, D2) →
/// publicación del evento <c>IncidentCommented</c> (SIN el cuerpo: sin PII).
/// </para>
/// <para>
/// Devuelve la entidad hija <see cref="IncidentComment"/> para que la Api (T4) responda
/// <c>201 Created + Location</c> con el <c>CommentId</c>.
/// </para>
/// <para>
/// El <paramref name="TenantId"/> y el <paramref name="ActorId"/> NUNCA viajan en la petición del
/// cliente (AGENTS §15).
/// </para>
/// </remarks>
public sealed record AddIncidentCommentCommand(Guid ActorId, Guid IncidentId, string Body, bool IsInternal)
    : ICommand<Result<IncidentComment>>;

public sealed class AddIncidentCommentCommandValidator : AbstractValidator<AddIncidentCommentCommand>
{
    public AddIncidentCommentCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();

        // NotEmpty falla con null, cadena vacía y SOLO espacios (el VO recorta 1..5.000); la
        // regla de longitud es null-safe (FV continúa la cadena por defecto).
        RuleFor(x => x.Body).NotEmpty();

        // Límite US-3: 1..5.000 TRAS recortar (replica el VO CommentBody para el 400 del
        // endpoint; el VO lo re-valida como invariante).
        RuleFor(x => x.Body)
            .Must(body => body is null || body.Trim().Length <= CommentBody.MaxLength)
            .WithMessage($"Comment body cannot exceed {CommentBody.MaxLength} characters");

        // IsInternal es bool: sin regla de forma (la autorización la aplica el handler, D9).
    }
}

public sealed class AddIncidentCommentCommandHandler(
    IIncidentRepository incidents,
    ITenantPermissionReader permissions,
    ITenantContext tenantContext,
    IUnitOfWork unitOfWork,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<AddIncidentCommentCommand, Result<IncidentComment>>
{
    public async Task<Result<IncidentComment>> Handle(AddIncidentCommentCommand request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<IncidentComment>(IncidentErrors.NoTenantContext);
        }

        var organizationId = OrganizationId.From(tenantId);

        // Guarda 1 — 404 uniforme (inexistente ≡ cross-tenant, sin oráculo).
        var incident = await incidents.GetAsync(
            IncidentId.From(request.IncidentId), organizationId, cancellationToken);
        if (incident is null)
        {
            return Result.Failure<IncidentComment>(IncidentErrors.NotFound);
        }

        // Guarda 2 — D9: solo si marca interno. El permiso (por BD por petición) es la segunda
        // barrera; sin él → 403 (semántica de permiso, T4 → Incident.InternalCommentForbidden).
        // Un comentario SIN marca es siempre público y no exige este permiso.
        if (request.IsInternal
            && !await permissions.HasPermissionAsync(
                request.ActorId, tenantId, IncidentPermissions.CommentInternal, cancellationToken))
        {
            return Result.Failure<IncidentComment>(IncidentErrors.InternalCommentForbidden);
        }

        // Guarda 3 — Domain: hija SOLO vía raíz (D8 bloquea en Closed → InvalidTransition 409;
        // los errores de forma del VO CommentBody se PROPAGAN tal cual → 400).
        var commentResult = incident.AddComment(
            ActorId.From(request.ActorId), request.Body, request.IsInternal, clock);
        if (commentResult.IsFailure)
        {
            return Result.Failure<IncidentComment>(commentResult.Error);
        }

        // Commit único del caso de uso (spec 016, D2): estampado de la hija nueva + save del
        // contexto compartido.
        await unitOfWork.CommitAsync(cancellationToken);

        await PublishDomainEventsAsync(incident, cancellationToken);

        return Result.Success(commentResult.Value);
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
