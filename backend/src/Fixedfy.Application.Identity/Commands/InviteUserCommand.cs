using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Messaging;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;

using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Invitación de un usuario por el Admin (spec 003, US-5/D2): membership <c>Invited</c> con
/// <c>PasswordChangeRequired=true</c>; el Admin fija la contraseña temporal (hash Argon2id, nunca
/// persistida en claro). El permiso <c>User:Invite</c> se verifica EN EL HANDLER contra la
/// membership activa en BD (AGENTS §13); la política de Api (T5) es defensa extra, no sustituto.
/// </summary>
/// <remarks>
/// El <paramref name="TenantId"/> SIEMPRE deriva del token autenticado (claim <c>tenant_id</c>),
/// nunca de un valor del cliente (AGENTS §15). El <paramref name="ActorId"/> es el usuario del
/// token; el <paramref name="IpAddress"/> solo alimenta los metadatos de auditoría (sin PII en
/// diff, H14).
/// </remarks>
public sealed record InviteUserCommand(
    Guid TenantId,
    Guid ActorId,
    string Email,
    string Role,
    string InitialPassword,
    string? IpAddress = null) : ICommand<Result<InvitedUser>>;
/// <summary>Datos para la respuesta 201 de T5 (`{ id, email, role, status, password-change-required }`).</summary>
public sealed record InvitedUser(
    Guid UserId,
    Guid MembershipId,
    string Role,
    bool PasswordChangeRequired);

public sealed class InviteUserCommandValidator : AbstractValidator<InviteUserCommand>
{
    public InviteUserCommandValidator()
    {
        RuleFor(x => x.TenantId).NotEmpty();
        RuleFor(x => x.ActorId).NotEmpty();

        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254);

        // El rol lo valida el VO de dominio (Role.Unknown); aquí solo forma.
        RuleFor(x => x.Role)
            .NotEmpty()
            .MaximumLength(32);

        // La política la valida el VO Password (D6); sin contraseña válida no hay invitación.
        RuleFor(x => x.InitialPassword)
            .NotEmpty()
            .MaximumLength(Password.MaximumLength);
    }
}

public sealed class InviteUserCommandHandler(
    IOrganizationRepository organizations,
    IUserRepository users,
    IMembershipPermissionsResolver permissions,
    IQuotaGuard quotaGuard,
    IPasswordHasher passwordHasher,
    DateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<InviteUserCommand, Result<InvitedUser>>
{
    public async Task<Result<InvitedUser>> Handle(InviteUserCommand request, CancellationToken cancellationToken)
    {
        // Autorización en el handler (AGENTS §13/§14): el permiso se resuelve POR PETICIÓN desde
        // la membership activa en BD (D5), nunca del claim de rol envejecido.
        if (!await permissions.HasPermissionAsync(
                UserId.From(request.ActorId),
                request.TenantId,
                Authorization.Permissions.UserInvite,
                cancellationToken))
        {
            return Result.Failure<InvitedUser>(TenancyErrors.Forbidden);
        }

        // Invariantes en DOMAIN (D6): rol desconocido y política de contraseña son errores del VO.
        var roleResult = Role.Create(request.Role);
        if (roleResult.IsFailure)
        {
            return Result.Failure<InvitedUser>(roleResult.Error);
        }

        var passwordResult = Password.Create(request.InitialPassword);
        if (passwordResult.IsFailure)
        {
            return Result.Failure<InvitedUser>(passwordResult.Error);
        }

        var emailResult = Email.Create(request.Email);
        if (emailResult.IsFailure)
        {
            return Result.Failure<InvitedUser>(emailResult.Error);
        }

        // F-01 (409 genérico sin causa): cualquier usuario existente con ese email — miembro de
        // esta organización, de otra, o sin membership — produce el MISMO código
        // EmailNotAvailable; la unicidad global (Users.Email / Memberships.UserId) es el árbitro
        // final ante carreras (constraint → excepción tipada → mismo código, jamás 500).
        var existingUser = await users.FindByEmailAsync(emailResult.Value.Value, cancellationToken);
        if (existingUser is not null)
        {
            return Result.Failure<InvitedUser>(TenancyErrors.EmailNotAvailable);
        }

        // El agregado se carga CON sus memberships (hijas solo vía raíz) para que
        // AddMembership evalúe sus invariantes sobre el estado completo.
        var organization = await organizations.GetByIdIncludingMembershipsAsync(
            OrganizationId.From(request.TenantId),
            cancellationToken);
        if (organization is null)
        {
            return Result.Failure<InvitedUser>(TenancyErrors.OrganizationNotFound);
        }

        // Hook de cuotas sin deuda de contrato (spec §6): con Billing desactivado el NoOp permite
        // siempre; el mapeo a 403 QuotaExceeded vive en Api.
        if (!quotaGuard.AllowInviteUser(request.TenantId))
        {
            throw new QuotaExceededException(request.TenantId, "maxUsers");
        }

        // Usuario invitado: identidad nueva con la contraseña temporal fijada por el Admin y
        // membership Invited con cambio de contraseña obligatorio (D2). Ola 2 (H4/D4): el tenant
        // vive SOLO en la membership; User.Create ya no lleva tenant.
        var userResult = User.Create(
            emailResult.Value,
            PasswordHash.CreateFromHash(passwordHasher.Hash(passwordResult.Value.Value)),
            clock);
        if (userResult.IsFailure)
        {
            return Result.Failure<InvitedUser>(userResult.Error);
        }

        var addResult = organization.AddMembership(
            userResult.Value.Id,
            roleResult.Value,
            MembershipStatus.Invited,
            passwordChangeRequired: true,
            clock);
        if (addResult.IsFailure)
        {
            return Result.Failure<InvitedUser>(addResult.Error);
        }

        // Ambos agregados al MISMO contexto compartido (H3): el único SaveChanges inserta
        // User + Membership en una sola transacción (el FK Memberships.UserId→Users.Id exige
        // que ambos viajen juntos).
        await users.AddAsync(userResult.Value, cancellationToken);

        // Boundary transaccional único (H3): User + Membership en una sola transacción implícita;
        // la carrera de email la arbitra el índice único (H13/F-01).
        try
        {
            await organizations.SaveChangesAsync(cancellationToken);
        }
        catch (UserIdentityConflictException)
        {
            return Result.Failure<InvitedUser>(TenancyErrors.EmailNotAvailable);
        }

        await PublishDomainEventsAsync(organization, cancellationToken);

        var membership = organization.Memberships.Single(member => member.UserId == userResult.Value.Id);

        return Result.Success(new InvitedUser(
            userResult.Value.Id.Value,
            membership.Id.Value,
            roleResult.Value.Value,
            membership.PasswordChangeRequired));
    }

    private async Task PublishDomainEventsAsync(Organization organization, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in organization.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        organization.ClearDomainEvents();
    }
}
