using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Identity.Events;
using FluentAssertions;
using MediatR;
using NSubstitute;

namespace Fixedfy.Application.Identity.Tests;

public class LogoutCommandHandlerTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly Guid _tenantId = Guid.NewGuid();

    private LogoutCommandHandler CreateHandler(InMemoryRefreshTokenStore store, IPublisher? publisher = null)
        => new(store, _clock, publisher ?? Substitute.For<IPublisher>());

    private static RefreshTokenConcurrencyException Concurrency()
        => new(new InvalidOperationException("EF"));

    [Fact]
    public async Task Logout_RevokesToken()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var secret = RefreshTokenSecret.Create();
        var token = TestUsers.CreateToken(user, secret, _tenantId, _clock);
        await store.AddAsync(token);

        var result = await CreateHandler(store).Handle(
            new LogoutCommand(secret, AllDevices: false, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        token.IsRevoked.Should().BeTrue();
    }

    [Fact]
    public async Task Logout_AllDevices_RevokesAll()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));

        var result = await CreateHandler(store).Handle(
            new LogoutCommand(null, AllDevices: true, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        store.Tokens.Should().OnlyContain(t => t.IsRevoked);
    }

    [Fact]
    public async Task Logout_UnknownToken_IsIdempotent()
    {
        var store = new InMemoryRefreshTokenStore();

        var result = await CreateHandler(store).Handle(
            new LogoutCommand("missing", AllDevices: false, null, null), default);

        result.IsSuccess.Should().BeTrue();
    }

    // ---------- 8.10: SEC-RES-001, logout idempotente en carrera logout ↔ refresh ----------

    /// <summary>
    /// SEC-RES-001 (a): el logout pierde la escritura condicional porque la rotación ganó la
    /// carrera y ya revocó el token. La re-lectura lo ve revocado ⇒ éxito idempotente, SIN 500 y
    /// SIN publicar de nuevo <see cref="UserLoggedOut"/>; el motivo de revocación es el del
    /// ganador ("Rotated"), nunca una revocación extra del logout.
    /// </summary>
    [Fact]
    public async Task Logout_Individual_ConcurrencyLost_TokenAlreadyRevoked_ReturnsSuccessWithoutEvent()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var secret = RefreshTokenSecret.Create();
        var token = TestUsers.CreateToken(user, secret, _tenantId, _clock);
        var store = new InMemoryRefreshTokenStore
        {
            SaveChangesFailure = Concurrency(),
            SaveChangesFailureOnce = true,
            RevertPendingRevokeOnConcurrencyFailure = true,
            ConcurrencyWinnerAction = () => token.Revoke("Rotated", _clock),
        };
        await store.AddAsync(token);
        var publisher = new RecordingPublisher();

        var result = await CreateHandler(store, publisher).Handle(
            new LogoutCommand(secret, AllDevices: false, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        token.RevokedReason.Should().Be("Rotated");
        publisher.Published.Should().BeEmpty();
    }

    /// <summary>
    /// SEC-RES-001 (b): el guardado falla pero la re-lectura ve el token aún ACTIVO (caso raro).
    /// El handler reintenta revocar + guardar sobre la entidad recién leída ⇒ éxito y el evento
    /// <see cref="UserLoggedOut"/> se publica exactamente una vez.
    /// </summary>
    [Fact]
    public async Task Logout_Individual_ConcurrencyLost_TokenStillActiveAtReread_RetriesAndSucceeds()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var secret = RefreshTokenSecret.Create();
        var token = TestUsers.CreateToken(user, secret, _tenantId, _clock);
        var store = new InMemoryRefreshTokenStore
        {
            SaveChangesFailure = Concurrency(),
            SaveChangesFailureOnce = true,
            RevertPendingRevokeOnConcurrencyFailure = true,
        };
        await store.AddAsync(token);
        var publisher = new RecordingPublisher();

        var result = await CreateHandler(store, publisher).Handle(
            new LogoutCommand(secret, AllDevices: false, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        token.RevokedReason.Should().Be("UserLoggedOut");
        publisher.Published.OfType<UserLoggedOut>().Should().ContainSingle();
    }

    /// <summary>
    /// SEC-RES-001: si el conflicto persiste en el reintento CON el token aún activo, el handler
    /// relanza la excepción (fallo explícito): no se reporta éxito dejando vivo un token que el
    /// usuario pidió revocar.
    /// </summary>
    [Fact]
    public async Task Logout_Individual_ConcurrencyPersistent_TokenStillActive_Rethrows()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var secret = RefreshTokenSecret.Create();
        var token = TestUsers.CreateToken(user, secret, _tenantId, _clock);
        var store = new InMemoryRefreshTokenStore
        {
            SaveChangesFailure = Concurrency(), // persistente: falla en cada guardado
            RevertPendingRevokeOnConcurrencyFailure = true,
        };
        await store.AddAsync(token);
        var publisher = new RecordingPublisher();

        Func<Task> act = () => CreateHandler(store, publisher).Handle(
            new LogoutCommand(secret, AllDevices: false, user.Id, _tenantId), default);

        await act.Should().ThrowAsync<RefreshTokenConcurrencyException>();
        publisher.Published.Should().BeEmpty();
    }

    /// <summary>
    /// SEC-RES-001 (c): el logout global pierde el primer guardado; el reintento re-ejecuta
    /// <c>RevokeAllForUserAsync</c> con re-lectura fresca ⇒ éxito y evento único.
    /// </summary>
    [Fact]
    public async Task Logout_AllDevices_ConcurrencyLost_RetriesFreshRevokeAll_Succeeds()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore
        {
            SaveChangesFailure = Concurrency(),
            SaveChangesFailureOnce = true,
        };
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        var publisher = new RecordingPublisher();

        var result = await CreateHandler(store, publisher).Handle(
            new LogoutCommand(null, AllDevices: true, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        store.Tokens.Should().OnlyContain(t => t.IsRevoked);
        var published = publisher.Published.OfType<UserLoggedOut>().Should().ContainSingle().Subject;
        published.AllDevices.Should().BeTrue();
    }

    /// <summary>
    /// SEC-RES-001 (d): conflicto persistente en el logout global ⇒ relanza la excepción (fallo
    /// explícito): un logout-all que reporte éxito no puede dejar tokens activos sin revocar.
    /// </summary>
    [Fact]
    public async Task Logout_AllDevices_ConcurrencyPersistent_Rethrows()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore
        {
            SaveChangesFailure = Concurrency(), // persistente: agota los 2 reintentos
        };
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        var publisher = new RecordingPublisher();

        Func<Task> act = () => CreateHandler(store, publisher).Handle(
            new LogoutCommand(null, AllDevices: true, user.Id, _tenantId), default);

        await act.Should().ThrowAsync<RefreshTokenConcurrencyException>();
        publisher.Published.Should().BeEmpty();
    }

    // ---------- 8.12: TOCTOU-1, hijo de rotación confirmado tras el último save del logout-all ----------

    /// <summary>
    /// TOCTOU-1: la rotación ganadora confirma el INSERT de su hijo DESPUÉS del save del
    /// logout-all (la revocación no lo vio: no existía al leer). Con la corrección, la
    /// verificación POST-guardado lo detecta en la re-lectura, lo revoca en el siguiente intento
    /// (dentro del límite) y devuelve éxito SIN dejar tokens activos. Sin la corrección este test
    /// falla: el bucle salía por "save sin conflicto" y el hijo quedaba activo tras un 204.
    /// </summary>
    [Fact]
    public async Task Logout_AllDevices_ChildInsertedAfterLastSave_IsDetectedAndRevokedOnReread()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var insertions = 0;
        store.PostSaveWinnerAction = () =>
        {
            // Solo la PRIMERA rotación aterriza tarde: reproduce la ventana de TOCTOU-1.
            if (insertions++ == 0)
            {
                store.Tokens.Add(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
            }
        };
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        var publisher = new RecordingPublisher();

        var result = await CreateHandler(store, publisher).Handle(
            new LogoutCommand(null, AllDevices: true, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        store.Tokens.Should().OnlyContain(t => t.IsRevoked);
        var published = publisher.Published.OfType<UserLoggedOut>().Should().ContainSingle().Subject;
        published.AllDevices.Should().BeTrue();
    }

    /// <summary>
    /// TOCTOU-1: si una rotación reinserta un hijo activo tras CADA guardado, el límite de
    /// intentos se agota con activos residuales ⇒ el handler PROPAGA el fallo (nunca un 204 que
    /// reporte éxito dejando sesiones vivas).
    /// </summary>
    [Fact]
    public async Task Logout_AllDevices_ActiveTokensPersistAfterAttemptLimit_Rethrows()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        // Cada guardado exitoso del logout-all va seguido de un INSERT tardío del ganador.
        store.PostSaveWinnerAction = () => store.Tokens.Add(
            TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        var publisher = new RecordingPublisher();

        Func<Task> act = () => CreateHandler(store, publisher).Handle(
            new LogoutCommand(null, AllDevices: true, user.Id, _tenantId), default);

        await act.Should().ThrowAsync<RefreshTokenConcurrencyException>();
        publisher.Published.Should().BeEmpty();
    }
}
