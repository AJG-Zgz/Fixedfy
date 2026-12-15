using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Fixedfy.Application.Identity.Tests;

public class LoginCommandHandlerTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakePasswordHasher _hasher = new();
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly RecordingAuditLogger _audit = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private LoginCommandHandler CreateHandler(User? user = null)
        => CreateHandler(_hasher, _rateLimiter, user);

    private LoginCommandHandler CreateHandler(IPasswordHasher hasher, User? user = null)
        => CreateHandler(hasher, new FakeRateLimiter(), user);

    private LoginCommandHandler CreateHandler(IRateLimiter rateLimiter, User? user = null)
        => CreateHandler(_hasher, rateLimiter, user);

    private LoginCommandHandler CreateHandler(IPasswordHasher hasher, IRateLimiter rateLimiter, User? user)
        => CreateHandler(hasher, rateLimiter, user, TestMemberships.Active(_tenantId));

    private LoginCommandHandler CreateHandler(
        IPasswordHasher hasher,
        IRateLimiter rateLimiter,
        User? user,
        MembershipSnapshot? membership)
        => new(
            new InMemoryUserRepository(user is null ? [] : [user]),
            hasher,
            new InMemoryRefreshTokenStore(),
            rateLimiter,
            new FakeJwtTokenGenerator(),
            new FakeMembershipResolver(membership),
            Substitute.For<IPublisher>(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            new FakeChallengeTokenGenerator());

    [Fact]
    public async Task Login_Success_ReturnsTokens()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AccessToken.Should().StartWith("access-token-");
        result.Value.RefreshToken.Should().NotBeNullOrEmpty();
        result.Value.TenantId.Should().Be(_tenantId);
        user.LastLoginAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "WrongPass123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        user.AccessFailedCount.Should().Be(1);
    }

    [Fact]
    public async Task Login_Locked_Returns403()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        for (var i = 0; i < 5; i++)
        {
            user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);
        }

        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.AccountLocked.Code);
    }

    [Fact]
    public async Task Login_RateLimit_Returns429()
    {
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(5));
        var handler = CreateHandler(TestUsers.CreateUser(clock: _clock));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
    }

    [Fact]
    public async Task Login_RateLimiterUnavailable_FailsClosed()
    {
        _rateLimiter.Failure = new RateLimiterUnavailableException();
        var handler = CreateHandler(TestUsers.CreateUser(clock: _clock));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.RateLimiterUnavailable.Code);
    }

    /// <summary>
    /// CO-007 (tarea 8.3): un email inexistente ejecuta la MISMA verificación Argon2id que un
    /// usuario real — derivación de un hash señuelo y verificación de la contraseña contra él —
    /// antes del 401 idéntico, para que la latencia no delatee cuentas existentes.
    /// </summary>
    [Fact]
    public async Task Login_UnknownEmail_RunsDummyVerification_BeforeIdenticalFailure()
    {
        var hasher = new CountingPasswordHasher();
        var handler = CreateHandler(hasher, user: null);

        var result = await handler.Handle(
            new LoginCommand("missing@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);

        // Se derivó UN hash señuelo y la contraseña se verificó contra él (nunca contra el hash
        // de un usuario, que no existe): el coste de CPU equivale al camino de usuario real.
        hasher.HashCalls.Should().HaveCount(1);
        var dummyHash = hasher.HashCalls.Single();
        hasher.VerifyCalls.Should().ContainSingle(call =>
            call.Password == "Secret123!" && call.Hash == dummyHash);
    }

    /// <summary>
    /// BE-A-01 (AUD-01): una cuenta INACTIVA ejecuta la MISMA verificación señuelo (EXACTAMENTE
    /// una llamada a <c>IPasswordHasher.Verify</c>) antes del 401 idéntico — con la ecualización
    /// incompleta, la rama rápida delataría qué cuentas están desactivadas (enumeración parcial
    /// del estado). La verificación va contra el hash señuelo, NUNCA contra el hash real de la
    /// cuenta (que no debe quedar attackable como credencial).
    /// </summary>
    [Fact]
    public async Task Login_InactiveAccount_RunsDummyVerification_BeforeIdenticalFailure()
    {
        var hasher = new CountingPasswordHasher();
        var user = TestUsers.CreateUser(clock: _clock);
        user.Deactivate();
        var handler = CreateHandler(hasher, user);

        var result = await handler.Handle(
            new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);

        hasher.HashCalls.Should().HaveCount(1);
        var dummyHash = hasher.HashCalls.Single();
        dummyHash.Should().NotBe(user.PasswordHash.Value);
        hasher.VerifyCalls.Should().ContainSingle(call =>
            call.Password == "Secret123!" && call.Hash == dummyHash);
    }

    /// <summary>
    /// BE-A-01 (AUD-01): la rama de contraseña errónea también hace EXACTAMENTE UNA verificación
    /// (contra el hash real de la cuenta), de modo que las tres ramas de 401 comparten el coste
    /// Argon2id y ninguna es distinguible por timing desde el cliente.
    /// </summary>
    [Fact]
    public async Task Login_WrongPassword_PerformsExactlyOneVerification()
    {
        var hasher = new CountingPasswordHasher();
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(hasher, user);

        var result = await handler.Handle(
            new LoginCommand("user@fixedfy.test", "WrongPass123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);

        hasher.HashCalls.Should().BeEmpty(); // usuario existente: no se deriva señuelo.
        hasher.VerifyCalls.Should().ContainSingle(call =>
            call.Password == "WrongPass123!" && call.Hash == user.PasswordHash.Value);
    }

    /// <summary>
    /// BE-A-01 (AUD-01): la verificación señuelo de la cuenta inactiva usa el hash señuelo
    /// PEREZOSO (una sola derivación aunque haya varios intentos), mismo patrón CO-007.
    /// </summary>
    [Fact]
    public async Task Login_InactiveAccount_ReusesDummyHash_AcrossAttempts()
    {
        var hasher = new CountingPasswordHasher();
        var user = TestUsers.CreateUser(clock: _clock);
        user.Deactivate();
        var handler = CreateHandler(hasher, user);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var result = await handler.Handle(
                new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

            result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        }

        hasher.HashCalls.Should().HaveCount(1);
        hasher.VerifyCalls.Should().HaveCount(3);
        hasher.VerifyCalls.Select(call => call.Hash).Should().OnlyContain(hash => hash == hasher.HashCalls.Single());
    }

    /// <summary>
    /// CO-001 (tarea 8.3): partición adicional solo-IP. Once intentos desde la MISMA IP con
    /// emails distintos agotan la ventana de la IP y el undécimo recibe 429, aunque cada
    /// partición {ip}:{email} individual estuviera por debajo del límite.
    /// </summary>
    [Fact]
    public async Task Login_ElevenAttemptsSameIpDistinctEmails_Returns429OnEleventh()
    {
        var limiter = new CountingRateLimiter();
        var handler = CreateHandler(limiter, user: null);

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var result = await handler.Handle(
                new LoginCommand($"user{attempt}@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

            result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code, $"intento {attempt}");
        }

        var eleventh = await handler.Handle(
            new LoginCommand("user11@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        eleventh.IsFailure.Should().BeTrue();
        eleventh.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
    }

    /// <summary>
    /// Regresión CO-001: la partición original <c>{ip}:{email}</c> sigue limitando. (En 002 la
    /// clave por email lleva la IP; el límite solo-email puro llegará con el login por tenant
    /// de la spec 003.)
    /// </summary>
    [Fact]
    public async Task Login_ElevenAttemptsSameIpAndEmail_Returns429OnEleventh()
    {
        var limiter = new CountingRateLimiter();
        var handler = CreateHandler(limiter, user: null);

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var result = await handler.Handle(
                new LoginCommand("same@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

            result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code, $"intento {attempt}");
        }

        var eleventh = await handler.Handle(
            new LoginCommand("same@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        eleventh.IsFailure.Should().BeTrue();
        eleventh.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
    }

    [Fact]
    public async Task Login_NoMembership_Returns403()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(_hasher, _rateLimiter, user, membership: null);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.NoActiveMembership.Code);
    }

    /// <summary>
    /// F-02 (spec 003): el tenant del token sale EXCLUSIVAMENTE de la membership resuelta en BD.
    /// Ola 2 (H4): el agregado User ya NO tiene campo de tenant — la compilación misma garantiza
    /// que no puede haber fallback (el property fue retirado; ver UserTests.User_Create_HasNoTenantField).
    /// </summary>
    [Fact]
    public async Task Login_TenantComesExclusivelyFromResolvedMembership()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var membershipTenant = Guid.NewGuid();
        var handler = CreateHandler(_hasher, _rateLimiter, user, TestMemberships.Active(membershipTenant));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TenantId.Should().Be(membershipTenant);
    }

    /// <summary>US-2: la membership Desactivated no es usable ⇒ 403 NoActiveMembership.</summary>
    [Fact]
    public async Task Login_DeactivatedMembership_Returns403NoActiveMembership()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(
            _hasher,
            _rateLimiter,
            user,
            TestMemberships.Active(_tenantId, status: "Deactivated"));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.NoActiveMembership.Code);
    }

    /// <summary>
    /// US-6: un usuario <c>Invited</c> puede login SOLO para cambiar contraseña; la respuesta
    /// reporta <c>PasswordChangeRequired</c> (T5 lo serializa como `password-change-required`).
    /// </summary>
    [Fact]
    public async Task Login_InvitedMembershipWithPasswordChangeRequired_ReportsFlag()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(
            _hasher,
            _rateLimiter,
            user,
            TestMemberships.Active(_tenantId, status: "Invited", passwordChangeRequired: true));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.PasswordChangeRequired.Should().BeTrue();
    }

    [Fact]
    public async Task Login_ActiveMembership_ReportsNoPasswordChangeRequired()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.PasswordChangeRequired.Should().BeFalse();
    }
}

