using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Aprovisionamiento self-service de una organización (spec 003, US-1/D1): endpoint anónimo con
/// rate-limit 5/60min/IP (los 409 también consumen cuota: no es oráculo de slugs). Toca DOS
/// agregados (<c>Organization</c> + su membership fundadora, y <c>User</c>) — desviación
/// documentada de "un agregado por transacción" — con boundary transaccional único (H3): un solo
/// <see cref="IOrganizationRepository.SaveChangesAsync"/> al final sobre el contexto compartido.
/// </summary>
/// <param name="IpAddress">IP del cliente (metadatos de auditoría/rate-limit; nunca PII en diff).</param>
/// <param name="UserAgent">User-Agent del cliente (metadatos de auditoría).</param>
public sealed record ProvisionOrganizationCommand(
    string OrganizationName,
    string Slug,
    string AdminEmail,
    string AdminPassword,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<ProvisionedOrganization>>;

/// <summary>Datos para la respuesta 201 (T5 compone el cuerpo `{ id, name, slug, createdAt }`).</summary>
public sealed record ProvisionedOrganization(
    Guid OrganizationId,
    string Name,
    string Slug,
    DateTimeOffset CreatedAt,
    Guid AdminUserId);

public sealed class ProvisionOrganizationCommandValidator : AbstractValidator<ProvisionOrganizationCommand>
{
    public ProvisionOrganizationCommandValidator()
    {
        RuleFor(x => x.OrganizationName)
            .NotEmpty()
            .MaximumLength(Organization.NameMaxLength);

        // La FORMA fina del slug (regex, reservados) la valida el VO de dominio; aquí solo forma
        // grosera de entrada (400 por validation behavior).
        RuleFor(x => x.Slug)
            .NotEmpty()
            .MaximumLength(Slug.MaxLength);

        RuleFor(x => x.AdminEmail)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254);

        // La política (mayúscula+minúscula+dígito+símbolo) la valida el VO Password (D6).
        RuleFor(x => x.AdminPassword)
            .NotEmpty()
            .MaximumLength(Password.MaximumLength);
    }
}

public sealed class ProvisionOrganizationCommandHandler(
    IOrganizationRepository organizations,
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IRateLimiter rateLimiter,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options) : IRequestHandler<ProvisionOrganizationCommand, Result<ProvisionedOrganization>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<ProvisionedOrganization>> Handle(
        ProvisionOrganizationCommand request,
        CancellationToken cancellationToken)
    {
        // Rate-limit PRIMERO (antes de cualquier lookup de slug/email): IRateLimiter.CheckAsync
        // registra el intento, así los 409 SlugTaken/EmailNotAvailable también consumen cuota
        // (US-1: el endpoint no puede usarse como oráculo de slugs). La validación de FORMA del
        // pipeline (FluentValidation) precede al handler por diseño del pipeline MediatR: los
        // rechazos por forma (400) no consumen cuota; los rechazos por estado (409) sí.
        // Fail-closed: si el almacén de contadores falla, no se provisiona nada.
        try
        {
            var decision = await rateLimiter.CheckAsync(
                $"ratelimit:provisioning:ip:{request.IpAddress ?? "unknown"}",
                _options.RateLimitProvisioningMax,
                TimeSpan.FromMinutes(_options.RateLimitProvisioningWindowMinutes),
                cancellationToken);

            if (!decision.IsAllowed)
            {
                return Result.Failure<ProvisionedOrganization>(TenancyErrors.RateLimitExceeded);
            }
        }
        catch (RateLimiterUnavailableException)
        {
            return Result.Failure<ProvisionedOrganization>(TenancyErrors.RateLimiterUnavailable);
        }

        // Validación de invariantes en DOMAIN (D6): los VOs son la fuente de los errores 400
        // (Slug.Reserved/InvalidFormat…, Password.*…); Application no duplica reglas.
        var passwordResult = Password.Create(request.AdminPassword);
        if (passwordResult.IsFailure)
        {
            return Result.Failure<ProvisionedOrganization>(passwordResult.Error);
        }

        var slugResult = Slug.Create(request.Slug);
        if (slugResult.IsFailure)
        {
            return Result.Failure<ProvisionedOrganization>(slugResult.Error);
        }

        var emailResult = Email.Create(request.AdminEmail);
        if (emailResult.IsFailure)
        {
            return Result.Failure<ProvisionedOrganization>(emailResult.Error);
        }

        var normalizedEmail = emailResult.Value.Value;

        // Precomprobaciones de unicidad (el índice único sigue siendo el árbitro final ante
        // carreras, H13). Email existente globalmente ⇒ 409 genérico (F-01): el mismo código sin
        // revelar si el usuario pertenece a esta u otra organización (F-04: el squatting de email
        // queda como riesgo residual documentado, mitigación en 009).
        var existingUser = await users.FindByEmailAsync(normalizedEmail, cancellationToken);
        if (existingUser is not null)
        {
            return Result.Failure<ProvisionedOrganization>(TenancyErrors.EmailNotAvailable);
        }

        var existingOrganization = await organizations.GetBySlugAsync(slugResult.Value.Value, cancellationToken);
        if (existingOrganization is not null)
        {
            return Result.Failure<ProvisionedOrganization>(TenancyErrors.SlugTaken);
        }

        // Fundador: usuario activo con la contraseña fijada en el formulario (hash Argon2id) y
        // membership Active con rol TenantAdmin, SIN cambio de contraseña obligatorio (D1).
        // La membership la crea `Organization.Provision` vía la raíz (hijas solo vía raíz).
        // Ola 2 (H4/D4): User.Create ya no lleva tenant — el tenant vive SOLO en la membership.
        var userResult = User.Create(
            emailResult.Value,
            PasswordHash.CreateFromHash(passwordHasher.Hash(passwordResult.Value.Value)),
            clock);
        if (userResult.IsFailure)
        {
            return Result.Failure<ProvisionedOrganization>(userResult.Error);
        }

        // El slug (unicidad) y el invariante de último admin viven en la raíz.
        var organizationResult = Organization.Provision(
            request.OrganizationName,
            request.Slug,
            userResult.Value.Id,
            clock);
        if (organizationResult.IsFailure)
        {
            return Result.Failure<ProvisionedOrganization>(organizationResult.Error);
        }

        var organization = organizationResult.Value;

        // Ambos agregados al MISMO contexto compartido (H3): el único SaveChanges inserta
        // Organization + Membership + User en una sola transacción.
        await users.AddAsync(userResult.Value, cancellationToken);
        await organizations.AddAsync(organization, cancellationToken);

        // Boundary transaccional único (H3): el SaveChanges confirma Organization + Membership +
        // User en UNA transacción implícita; ante carrera de slug/email la implementación traduce
        // la violación del índice único a las excepciones tipadas del puerto (H13/F-01) y nada se
        // persiste a medias (el mapeo a 409 ProblemDetails lo hace T5).
        try
        {
            await organizations.SaveChangesAsync(cancellationToken);
        }
        catch (OrganizationSlugConflictException)
        {
            return Result.Failure<ProvisionedOrganization>(TenancyErrors.SlugTaken);
        }
        catch (UserIdentityConflictException)
        {
            return Result.Failure<ProvisionedOrganization>(TenancyErrors.EmailNotAvailable);
        }

        await PublishDomainEventsAsync(organization, cancellationToken);

        return Result.Success(new ProvisionedOrganization(
            organization.Id.Value,
            organization.Name,
            organization.Slug.Value,
            organization.CreatedAt,
            userResult.Value.Id.Value));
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
