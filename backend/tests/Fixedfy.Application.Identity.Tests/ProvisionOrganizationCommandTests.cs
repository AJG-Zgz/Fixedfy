using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>Casos de uso US-1 (spec 003): aprovisionamiento self-service de organización.</summary>
public class ProvisionOrganizationCommandTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakePasswordHasher _hasher = new();
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly InMemoryUserRepository _users = new();
    private readonly InMemoryOrganizationRepository _organizations = new();

    private const string ValidPassword = "S3gura!2026";

    private ProvisionOrganizationCommandHandler CreateHandler() =>
        new(
            _organizations,
            _users,
            _hasher,
            _rateLimiter,
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

    private static ProvisionOrganizationCommand Command(
        string slug = "acme",
        string email = "ana@acme.test",
        string password = ValidPassword,
        string name = "Acme Soporte") =>
        new(name, slug, email, password, "10.0.0.1", "test-agent");

    [Fact]
    public async Task Provision_ValidRequest_CreatesOrganizationUserAndFounderMembership()
    {
        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Name.Should().Be("Acme Soporte");
        result.Value.Slug.Should().Be("acme");
        result.Value.CreatedAt.Should().Be(_clock.UtcNow);

        // El fundador quedó registrado con su membership Active TenantAdmin en la nueva org
        // (ola 2, D4: el usuario no lleva tenant; la membership es la única fuente).
        var founder = await _users.FindByEmailAsync("ana@acme.test");
        founder.Should().NotBeNull();

        var organization = await _organizations.GetByIdIncludingMembershipsAsync(
            Domain.Identity.ValueObjects.OrganizationId.From(result.Value.OrganizationId));
        organization.Should().NotBeNull();
        organization!.IsActive.Should().BeTrue();
        var membership = organization.Memberships.Single();
        membership.UserId.Should().Be(founder!.Id);
        membership.Role.Value.Should().Be("TenantAdmin");
        membership.Status.Value.Should().Be("Active");
        membership.PasswordChangeRequired.Should().BeFalse();
        result.Value.AdminUserId.Should().Be(founder.Id.Value);
    }

    /// <summary>
    /// H3 (boundary transaccional único): el caso de uso toca 2 agregados y ejecuta EXACTAMENTE
    /// UN SaveChanges del contexto compartido (una única transacción implícita).
    /// </summary>
    [Fact]
    public async Task Provision_Success_UsesSingleSaveChanges()
    {
        await CreateHandler().Handle(Command(), default);

        _organizations.SaveChangesCalls.Should().Be(1);
    }

    /// <summary>H7/US-8: el audit de la mutación registrada como OrganizationProvisioned.</summary>
    [Fact]
    public async Task Provision_Success_WritesProvisionedAuditEntry()
    {
        var audit = new RecordingAuditLogger();
        var behavior = new Behaviors.AuditingBehavior<ProvisionOrganizationCommand, Result<ProvisionedOrganization>>(
            audit, _users, new FakeMembershipResolver(null), _clock);

        var response = await CreateHandler().Handle(Command(), default);
        await behavior.Handle(Command(), () => Task.FromResult(response), default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("OrganizationProvisioned");
        entry.Entity.Should().Be("Organization");
        entry.TenantId.Should().Be(response.Value.OrganizationId);
        entry.ActorId.Should().Be(response.Value.AdminUserId);
        entry.Diff.Should().Contain("10.0.0.1").And.Contain("test-agent");
        // H14: sin email ni contraseñas en el diff.
        entry.Diff.Should().NotContain("ana@acme.test").And.NotContain(ValidPassword);
    }

    [Fact]
    public async Task Provision_SlugAlreadyTaken_Returns409SlugTaken()
    {
        var (existing, _) = TestTenancy.CreateOrganization("acme");
        await _organizations.AddAsync(existing);

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.SlugTaken.Code);
        // Sin datos de la otra organización (ni nombre ni id).
        result.Error.Description.Should().NotContain("Acme Soporte");
        result.Error.Description.Should().NotContain(existing.Id.Value.ToString());
    }

    [Fact]
    public async Task Provision_ReservedSlug_ReturnsDomainError()
    {
        var result = await CreateHandler().Handle(Command(slug: "api"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Slug.Reserved");
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Provision_InvalidSlugFormat_ReturnsDomainError()
    {
        var result = await CreateHandler().Handle(Command(slug: "ACME"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Slug.InvalidFormat");
    }

    [Theory]
    [InlineData("Corta1!")] // 7 caracteres: solo falla la longitud mínima
    public async Task Provision_WeakPasswords_ReturnsDomainPolicyError(string password)
    {
        var result = await CreateHandler().Handle(Command(password: password), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().StartWith("Password.");
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Provision_PasswordWithoutDigit_ReturnsMissingDigit()
    {
        var result = await CreateHandler().Handle(Command(password: "SinDigito!"), default);

        result.Error.Code.Should().Be("Password.MissingDigit");
    }

    /// <summary>F-01: email existente globalmente (aunque sea de OTRA organización) ⇒ 409 genérico.</summary>
    [Fact]
    public async Task Provision_EmailExistsInAnotherOrganization_ReturnsGenericEmailNotAvailable()
    {
        var (otherOrg, otherAdmin) = TestTenancy.CreateOrganization("other");
        await _organizations.AddAsync(otherOrg);
        await _users.AddAsync(otherAdmin);

        var result = await CreateHandler().Handle(Command(email: "admin@acme.test"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.EmailNotAvailable.Code);
        // Sin revelar la existencia/membership de la otra organización.
        result.Error.Description.Should().NotContain("other");
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Provision_RateLimitExceeded_Returns429WithoutProcessing()
    {
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(10));

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.RateLimitExceeded.Code);
        _rateLimiter.Calls.Should().Be(1);
        // Rate-limit ANTES de cualquier lookup: el limiter se consultó una vez y nada se procesó.
        _organizations.SaveChangesCalls.Should().Be(0);
        (await _users.FindByEmailAsync("ana@acme.test")).Should().BeNull();
    }

    [Fact]
    public async Task Provision_RateLimiterUnavailable_FailsClosed()
    {
        _rateLimiter.Failure = new RateLimiterUnavailableException();

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.RateLimiterUnavailable.Code);
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    /// <summary>
    /// US-1: los 409 SlugTaken TAMBIÉN consumen cuota (el endpoint no puede usarse como oráculo
    /// de slugs): 5 intentos con slug ocupado agotan la ventana y el 6º recibe 429.
    /// </summary>
    [Fact]
    public async Task Provision_SlugTakenAttempts_ConsumeRateLimit()
    {
        var (existing, _) = TestTenancy.CreateOrganization("acme");
        await _organizations.AddAsync(existing);

        var limiter = new CountingRateLimiter();
        var handler = new ProvisionOrganizationCommandHandler(
            _organizations, _users, _hasher, limiter, _clock,
            Substitute.For<IPublisher>(), Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var result = await handler.Handle(Command(), default);
            result.Error.Code.Should().Be(TenancyErrors.SlugTaken.Code, $"intento {attempt}");
        }

        var sixth = await handler.Handle(Command(), default);
        sixth.Error.Code.Should().Be(TenancyErrors.RateLimitExceeded.Code);
        limiter.Keys.Should().OnlyContain(key => key.StartsWith("ratelimit:provisioning:ip:"));
    }

    /// <summary>H13: la carrera de slug la arbitra el índice único; su violación traducida a 409.</summary>
    [Fact]
    public async Task Provision_SlugUniqueIndexRace_ReturnsSlugTaken()
    {
        _organizations.SaveChangesFailure = new OrganizationSlugConflictException(
            new InvalidOperationException("UX_Organizations_Slug"));

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.SlugTaken.Code);
    }

    /// <summary>F-01: la carrera de email (índice único) también deriva al 409 genérico.</summary>
    [Fact]
    public async Task Provision_UserEmailUniqueIndexRace_ReturnsEmailNotAvailable()
    {
        _organizations.SaveChangesFailure = new UserIdentityConflictException(
            new InvalidOperationException("UX_Users_Email"));

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.EmailNotAvailable.Code);
    }
}
