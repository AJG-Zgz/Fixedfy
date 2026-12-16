using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>US-8 (spec 004): tick de retención — criterio estricto, idempotencia, NoOp, S-03.</summary>
public class RetentionTickTests
{
    private static readonly DateTimeOffset Base = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(Base);
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRetentionStore _retentionStore = new();
    private readonly RecordingAuditLogger _audit = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly TwoFactorUserRepository _users = new();

    private RetentionAnonymizationTickCommandHandler CreateHandler(bool enabled = true, int days = 90)
        => new(
            _users,
            new SessionMetadataRefreshTokenStore(),
            new FakePasswordHasher(),
            _audit,
            _clock,
            _publisher,
            Microsoft.Extensions.Options.Options.Create(new RetentionOptions { Enabled = enabled, Days = days }),
            _retentionStore);

    /// <summary>Usuario INACTIVO con una membership desactivada <paramref name="deactivatedDaysAgo"/> días atrás.
    /// La organización SIEMPRE parte de un admin activo (fundador, invariante de 003) para que la
    /// transición Deactivated sea legítima.</summary>
    private (User User, Organization Organization) CreateDeactivatedUser(
        int deactivatedDaysAgo,
        string email = "user@fixedfy.test")
    {
        var user = TwoFactorTestSetup.CreateUser(_clock, email);
        user.Deactivate();
        _users.Add(user);
        var admin = TwoFactorTestSetup.CreateUser(_clock, "admin@acme.test");
        var organization = Organization.Provision("Acme Soporte", "acme", admin.Id, _clock).Value;
        Assert.True(organization
            .AddMembership(user.Id, Role.Agent, MembershipStatus.Active, false, _clock).IsSuccess);
        var membership = organization.Memberships.Single(m => m.UserId == user.Id);
        Assert.True(organization.SetStatus(membership.Id, MembershipStatus.Deactivated,
            new FakeClock(Base.Subtract(TimeSpan.FromDays(deactivatedDaysAgo)))).IsSuccess);
        _retentionStore.Organizations[organization.Id.Value] = organization;
        return (user, organization);
    }

    private static IReadOnlyList<UserMembershipState> DeactivatedStates(Organization organization, Guid userId) =>
        [.. organization.Memberships
            .Where(membership => membership.UserId.Value == userId)
            .Select(membership => new UserMembershipState(
                membership.Id.Value,
                organization.Id.Value,
                organization.Name,
                membership.Role.Value,
                membership.Status.Value,
                organization.IsActive,
                membership.CreatedAt,
                membership.ActivatedAt,
                membership.DeactivatedAt))];

    [Fact]
    public async Task Tick_CandidatePastThreshold_AnonymizesAuditsAndPublishes()
    {
        var (user, organization) = CreateDeactivatedUser(deactivatedDaysAgo: 95);
        _retentionStore.Candidates = [user.Id.Value];
        var handler = CreateHandler();

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Examined.Should().Be(1);
        result.Value.Anonymized.Should().Be(1);
        result.Value.Skipped.Should().Be(0);
        user.IsAnonymized.Should().BeTrue();
        user.IsActive.Should().BeFalse();
        organization.Memberships.Single(m => m.UserId == user.Id).Status.Value.Should().Be("Deactivated");

        // Auditoría por usuario: actor SISTEMA, tenant null, sin email/PII (H-14).
        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("RetentionAnonymized");
        entry.ActorId.Should().BeNull();
        entry.TenantId.Should().BeNull();
        entry.EntityId.Should().Be(user.Id.Value.ToString());
        entry.Diff.Should().BeNull();
        entry.IpAddress.Should().BeNull();
        entry.UserAgent.Should().BeNull();

        // Evento del job publicado (sin agregado).
        _publisher.Published.OfType<RetentionAnonymized>()
            .Should().ContainSingle().Which.UserId.Should().Be(user.Id);
    }

    [Fact]
    public async Task Tick_ThresholdStrict_89DaysIsNotProcessed()
    {
        var (user, _) = CreateDeactivatedUser(deactivatedDaysAgo: 89);
        _retentionStore.Candidates = [user.Id.Value];
        var handler = CreateHandler();

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Skipped.Should().Be(1);
        user.IsAnonymized.Should().BeFalse();
        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Tick_Idempotent_AlreadyAnonymizedCandidate_IsSkipped()
    {
        var (user, _) = CreateDeactivatedUser(deactivatedDaysAgo: 100);
        Assert.True(user.Anonymize(
            $"deleted-{user.Id.Value:N}@anonymized.invalid",
            PasswordHash.CreateFromHash("H:senuelo"),
            _clock).IsSuccess);
        _retentionStore.Candidates = [user.Id.Value];
        var handler = CreateHandler();

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Skipped.Should().Be(1);
        _audit.Entries.Should().BeEmpty();
    }

    /// <summary>S-03: reactivación de la membership entre selección y re-lectura ⇒ candidato descartado.</summary>
    [Fact]
    public async Task Tick_RevalidatedMembershipReactivated_CandidateDiscarded()
    {
        var (user, organization) = CreateDeactivatedUser(deactivatedDaysAgo: 100);
        _retentionStore.Candidates = [user.Id.Value];

        // El admin reactivó DESPUÉS del escaneo: el override simula el estado VIGENTE (Active,
        // sin DeactivatedAt) mientras el agregado del store conserva la desactivación antigua.
        _retentionStore.StatesOverride = new Dictionary<Guid, IReadOnlyList<UserMembershipState>>
        {
            [user.Id.Value] = [new UserMembershipState(
                organization.Memberships.Single(m => m.UserId == user.Id).Id.Value,
                organization.Id.Value,
                organization.Name,
                "Agent",
                "Active",
                true,
                Base,
                Base,
                null)],
        };

        var handler = CreateHandler();
        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Skipped.Should().Be(1);
        user.IsAnonymized.Should().BeFalse();
        organization.Memberships.Single(m => m.UserId == user.Id).Status.Value.Should().Be("Deactivated");
        _audit.Entries.Should().BeEmpty();
    }

    /// <summary>S-03: el usuario volvió a estar ACTIVO tras el escaneo ⇒ descartado.</summary>
    [Fact]
    public async Task Tick_RevalidatedUserStillActive_CandidateDiscarded()
    {
        // Escáner desfasado: lista al usuario como candidato (estados desactivados dentro del
        // umbral), pero el usuario RE-LEÍDO está ACTIVO (reactivado tras el escaneo).
        var user = TwoFactorTestSetup.CreateUser(_clock); // ACTIVO
        _users.Add(user);
        var admin = TwoFactorTestSetup.CreateUser(_clock, "admin@acme.test");
        var organization = Organization.Provision("Acme Soporte", "acme", admin.Id, _clock).Value;
        Assert.True(organization
            .AddMembership(user.Id, Role.Agent, MembershipStatus.Active, false, _clock).IsSuccess);
        var membership = organization.Memberships.Single(m => m.UserId == user.Id);
        Assert.True(organization.SetStatus(membership.Id, MembershipStatus.Deactivated,
            new FakeClock(Base.Subtract(TimeSpan.FromDays(100)))).IsSuccess);
        _retentionStore.Organizations[organization.Id.Value] = organization;
        _retentionStore.Candidates = [user.Id.Value];
        _retentionStore.StatesOverride = new Dictionary<Guid, IReadOnlyList<UserMembershipState>>
        {
            [user.Id.Value] = DeactivatedStates(organization, user.Id.Value),
        };
        var handler = CreateHandler();

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Skipped.Should().Be(1);
        user.IsAnonymized.Should().BeFalse();
        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Tick_CandidateWithoutMemberships_IsSkipped()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        user.Deactivate();
        _users.Add(user);
        _retentionStore.Candidates = [user.Id.Value]; // sin organizaciones en el fake
        var handler = CreateHandler();

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Skipped.Should().Be(1);
        user.IsAnonymized.Should().BeFalse();
        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Tick_NoCandidates_NoAuditAtAll()
    {
        var handler = CreateHandler();

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Examined.Should().Be(0);
        _audit.Entries.Should().BeEmpty(); // H-14: el NoOp no audita (solo el log del job)
        _publisher.Published.Should().BeEmpty();
    }

    /// <summary>
    /// DB-A-02 (AUD-01, opción a): una colisión de concurrencia en el commit del PRIMER
    /// candidato (helper de colisión existente: <c>TwoFactorUserRepository.SaveChangesFailure</c>,
    /// que simula la pérdida de la carrera — p. ej. el <c>Version</c> de un refresh token del
    /// lote traducida por el puerto) NO aborta el tick: ese candidato se salta y el segundo se
    /// anonimiza con su auditoría y su evento.
    /// </summary>
    [Fact]
    public async Task Tick_ConcurrencyCollisionOnFirstCandidate_SkipsOnlyThatCandidate()
    {
        var (first, _) = CreateDeactivatedUser(deactivatedDaysAgo: 100);
        var (second, _) = CreateDeactivatedUser(deactivatedDaysAgo: 101, email: "otro@acme.test");
        _retentionStore.Candidates = [first.Id.Value, second.Id.Value];

        // El helper de colisión existente falla el PRIMER SaveChanges (exactamente el commit del
        // candidato 1) y deja el segundo en verde.
        _users.SaveChangesFailure = new UserConcurrencyException();
        _users.SaveChangesFailureOnce = true;

        var handler = CreateHandler();
        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        // Solo el candidato en conflicto se saltó; el resto del lote se procesó.
        result.Value.Examined.Should().Be(2);
        result.Value.Skipped.Should().Be(1);
        result.Value.Anonymized.Should().Be(1);

        // La auditoría y el evento corresponden ÚNICAMENTE al candidato procesado.
        _audit.Entries.Should().ContainSingle().Which.EntityId.Should().Be(second.Id.Value.ToString());
        _publisher.Published.OfType<RetentionAnonymized>()
            .Should().ContainSingle().Which.UserId.Should().Be(second.Id);
    }

    [Fact]
    public async Task Tick_EnabledFalse_NoOpWithoutStoreReads()
    {
        var (user, _) = CreateDeactivatedUser(deactivatedDaysAgo: 200);
        _retentionStore.Candidates = [user.Id.Value];
        var handler = CreateHandler(enabled: false);

        var result = await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        result.Value.Examined.Should().Be(0);
        _retentionStore.GetCandidatesCalls.Should().Be(0);
        _retentionStore.GetStatesCalls.Should().Be(0);
        user.IsAnonymized.Should().BeFalse();
        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Tick_CutoffPassedToStore_IsStrictThreshold()
    {
        _retentionStore.Candidates = [];
        var handler = CreateHandler(days: 90);

        await handler.Handle(new RetentionAnonymizationTickCommand(), default);

        _retentionStore.CandidateCutoffs.Should().ContainSingle()
            .Which.Should().Be(Base.Subtract(TimeSpan.FromDays(90)));
    }
}
