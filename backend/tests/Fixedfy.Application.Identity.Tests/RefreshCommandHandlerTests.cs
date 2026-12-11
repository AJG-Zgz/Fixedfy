using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Fixedfy.Application.Identity.Tests;

public class RefreshCommandHandlerTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly Guid _tenantId = Guid.NewGuid();

    private RefreshCommandHandler CreateHandler(InMemoryRefreshTokenStore store, User user, MembershipSnapshot? membership = null)
        => new(
            store,
            new FakeJwtTokenGenerator(),
            new InMemoryUserRepository(user),
            new FakeMembershipResolver(membership ?? TestMemberships.Active(_tenantId)),
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

    [Fact]
    public async Task Refresh_Valid_RotatesToken()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var oldSecret = RefreshTokenSecret.Create();
        var oldToken = TestUsers.CreateToken(user, oldSecret, _tenantId, _clock);
        await store.AddAsync(oldToken);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(oldSecret), default);

        result.IsSuccess.Should().BeTrue();
        oldToken.IsRevoked.Should().BeTrue();
        store.Tokens.Should().HaveCount(2);
        store.Tokens.Single(t => t.Id != oldToken.Id).PreviousTokenHash.Should().Be(oldToken.TokenHash);
        result.Value.RefreshToken.Should().NotBe(oldSecret);
    }

    [Fact]
    public async Task Refresh_Reused_RevokesChain()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var reusedSecret = RefreshTokenSecret.Create();
        var reused = TestUsers.CreateToken(user, reusedSecret, _tenantId, _clock);
        var active = TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock);
        reused.Revoke("Rotated", _clock);
        await store.AddAsync(reused);
        await store.AddAsync(active);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(reusedSecret), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.TokenReused.Code);
        store.Tokens.Should().OnlyContain(t => t.IsRevoked);
    }

    [Fact]
    public async Task Refresh_Expired_Returns401()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var secret = RefreshTokenSecret.Create();
        var expired = TestUsers.CreateToken(user, secret, _tenantId, _clock, lifetime: TimeSpan.FromMinutes(-1));
        await store.AddAsync(expired);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(secret), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.RefreshExpired.Code);
    }

    [Fact]
    public async Task Refresh_MissingToken_Returns401()
    {
        var user = TestUsers.CreateUser(clock: _clock);

        var result = await CreateHandler(new InMemoryRefreshTokenStore(), user).Handle(new RefreshCommand(""), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.MissingRefreshToken.Code);
    }

    [Fact]
    public async Task Refresh_UnknownToken_Returns401()
    {
        var user = TestUsers.CreateUser(clock: _clock);

        var result = await CreateHandler(new InMemoryRefreshTokenStore(), user).Handle(new RefreshCommand("does-not-exist"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidRefreshToken.Code);
    }

    /// <summary>
    /// Rotación atómica (change `identity-refresh-atomic-rotation`, tarea 1.1): una rotación
    /// exitosa persiste la revocación del padre y la INSERT del hijo en EXACTAMENTE UN
    /// <c>SaveChangesAsync</c> (transacción implícita de EF), con el hijo ya trackeado en ese
    /// commit. Así la visibilidad del hijo coincide con la de la revocación y la ventana R-1
    /// (hijo confirmado tras el último save del logout-all) queda cerrada por construcción.
    /// </summary>
    [Fact]
    public async Task Refresh_SuccessfulRotation_PersistsRevocationAndChildInSingleSave()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var oldSecret = RefreshTokenSecret.Create();
        var oldToken = TestUsers.CreateToken(user, oldSecret, _tenantId, _clock);
        await store.AddAsync(oldToken);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(oldSecret), default);

        result.IsSuccess.Should().BeTrue();
        store.SaveChangesCalls.Should().Be(1);
        // El hijo ya estaba trackeado en el único save (análogo al change tracker de EF).
        store.TokenCountAtLastSave.Should().Be(2);
        oldToken.IsRevoked.Should().BeTrue();
        store.Tokens.Should().HaveCount(2);
    }

    /// <summary>
    /// CO-004 (tarea 8.2): si el almacén pierde la carrera de rotación (otra petición consumió
    /// el mismo token y la escritura condicional no encontró la versión esperada), el perdedor
    /// obtiene <c>TokenReused</c> — nunca una excepción — y NO emite tokens.
    /// </summary>
    [Fact]
    public async Task Refresh_ConcurrentRotationLost_ReturnsTokenReused()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore
        {
            SaveChangesFailure = new RefreshTokenConcurrencyException(new InvalidOperationException("EF")),
        };
        var secret = RefreshTokenSecret.Create();
        await store.AddAsync(TestUsers.CreateToken(user, secret, _tenantId, _clock));

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(secret), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.TokenReused.Code);
        // El perdedor NO rota: el token antiguo queda revocado en su intento y el fallo del save
        // (átomo en el almacén real) impide persistir la nueva cadena. En memoria el fake añade
        // antes de guardar; la atomicidad real se verifica dual-BD en AuthEndpointsDualDatabaseTests.
        store.Tokens.Should().Contain(t => t.TokenHash == RefreshTokenSecret.Hash(secret) && t.IsRevoked);
    }

    /// <summary>
    /// Spec 003 (design §3.4): el refresh REVALIDA la membership en cada uso; una membership
    /// desactivada corta la renovación con 403 NoActiveMembership aunque el token siga activo.
    /// </summary>
    [Fact]
    public async Task Refresh_DeactivatedMembership_Returns403NoActiveMembership()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var secret = RefreshTokenSecret.Create();
        await store.AddAsync(TestUsers.CreateToken(user, secret, _tenantId, _clock));

        var result = await CreateHandler(store, user, TestMemberships.Active(_tenantId, status: "Deactivated"))
            .Handle(new RefreshCommand(secret), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.NoActiveMembership.Code);
        // Sin renovación: no hay token hijo ni cadena nueva.
        store.Tokens.Should().ContainSingle();
    }

    /// <summary>
    /// H7/F-02: el tenant de la cadena renovada (token hijo, access token, respuesta) sale de la
    /// membership revalidada, no del dato del token padre (que se conserva solo como datum del
    /// RefreshToken); el usuario ya no lleva tenant (ola 2, D4/F-02).
    /// </summary>
    [Fact]
    public async Task Refresh_TenantDerivesFromRevalidatedMembership()
    {
        var user = TestUsers.CreateUser(clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var staleTenant = Guid.NewGuid();
        var secret = RefreshTokenSecret.Create();
        await store.AddAsync(TestUsers.CreateToken(user, secret, staleTenant, _clock));

        var currentTenant = Guid.NewGuid();
        var result = await CreateHandler(store, user, TestMemberships.Active(currentTenant))
            .Handle(new RefreshCommand(secret), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TenantId.Should().Be(currentTenant);
        store.Tokens.Single(t => t.PreviousTokenHash is not null).TenantId.Should().Be(currentTenant);
    }
}

