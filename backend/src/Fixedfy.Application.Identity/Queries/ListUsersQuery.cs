using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Identity.Queries;

/// <summary>
/// Listado de usuarios de la organización del token (spec 003, US-5): <c>GET /api/v1/users</c>.
/// Filtros opcionales <c>status</c>/<c>role</c> (contrato en minúsculas para status, mapeado a los
/// VOs canónicos) y paginación <c>page</c>/<c>pageSize</c> con techo de 100 (F-06: el clampeo lo
/// hace Api; el validador exige el rango ya clampeado). El permiso <c>User:List</c> se verifica
/// EN EL HANDLER contra la membership activa en BD (AGENTS §13: también en Queries).
/// </summary>
/// <remarks>
/// El <paramref name="TenantId"/> SIEMPRE deriva del token autenticado (claim
/// <c>tenant_id</c>), nunca de un valor del cliente (AGENTS §15); los ids de otras organizaciones
/// simplemente no aparecen (aislamiento A-no-ve-B, US-7).
/// </remarks>
public sealed record ListUsersQuery(
    Guid TenantId,
    Guid ActorId,
    string? Status,
    string? Role,
    int Page,
    int PageSize) : IQuery<Result<UsersPage>>;

/// <summary>Página del directorio con el total sin paginar (cabecera <c>X-Total-Count</c>).</summary>
public sealed record UsersPage(IReadOnlyList<UserDirectoryEntry> Items, int TotalCount);

public sealed class ListUsersQueryValidator : AbstractValidator<ListUsersQuery>
{
    public ListUsersQueryValidator()
    {
        RuleFor(x => x.TenantId).NotEmpty();
        RuleFor(x => x.ActorId).NotEmpty();

        // F-06: la Api clampea el techo (100); el validador exige el rango ya normalizado.
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);

        // Contrato: status ∈ { "invited", "active", "deactivated" } (tolerante a mayúsculas).
        RuleFor(x => x.Status)
            .Must(status => status is null
                || status.Trim().ToLowerInvariant() is "invited" or "active" or "deactivated")
            .WithMessage("Status must be 'invited', 'active' or 'deactivated'");

        // El rol lo valida el VO de dominio; aquí solo forma.
        RuleFor(x => x.Role)
            .MaximumLength(32);
    }
}

public sealed class ListUsersQueryHandler(
    IOrganizationRepository organizations,
    IMembershipPermissionsResolver permissions) : IRequestHandler<ListUsersQuery, Result<UsersPage>>
{
    public async Task<Result<UsersPage>> Handle(ListUsersQuery request, CancellationToken cancellationToken)
    {
        // Autorización en el handler (AGENTS §13/§14), por BD por petición (D5).
        if (!await permissions.HasPermissionAsync(
                UserId.From(request.ActorId),
                request.TenantId,
                Permissions.UserList,
                cancellationToken))
        {
            return Result.Failure<UsersPage>(TenancyErrors.Forbidden);
        }

        var organization = await organizations.GetByIdAsync(OrganizationId.From(request.TenantId), cancellationToken);
        if (organization is null)
        {
            return Result.Failure<UsersPage>(TenancyErrors.OrganizationNotFound);
        }

        MembershipStatus? status = null;
        if (request.Status is not null)
        {
            status = request.Status.Trim().ToLowerInvariant() switch
            {
                "invited" => MembershipStatus.Invited,
                "active" => MembershipStatus.Active,
                _ => MembershipStatus.Deactivated,
            };
        }

        Role? role = null;
        if (request.Role is not null)
        {
            var roleResult = Role.Create(request.Role);
            if (roleResult.IsFailure)
            {
                return Result.Failure<UsersPage>(roleResult.Error);
            }

            role = roleResult.Value;
        }

        var offset = (request.Page - 1) * request.PageSize;
        var items = await organizations.ListMembersAsync(
            organization.Id, status, role, offset, request.PageSize, cancellationToken);
        var totalCount = await organizations.CountMembersAsync(organization.Id, status, role, cancellationToken);

        return Result.Success(new UsersPage(items, totalCount));
    }
}
