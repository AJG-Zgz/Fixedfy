using System.Text.Json;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Behaviors;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Common;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

public class AuditingBehaviorTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private static AuditingBehavior<LoginCommand, Result<AuthTokens>> CreateLoginBehavior(
        RecordingAuditLogger audit,
        InMemoryUserRepository users,
        MembershipSnapshot? membership)
        => new(audit, users, new FakeMembershipResolver(membership), new FakeClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)));

    [Fact]
    public async Task AuditingBehavior_LoginFailed_WritesAuditLog()
    {
        var audit = new RecordingAuditLogger();
        // Sin usuario: email inexistente ⇒ actor/tenant null (S02).
        var behavior = CreateLoginBehavior(audit, new InMemoryUserRepository(), membership: null);
        var response = Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"),
            () => Task.FromResult(response),
            default);

        audit.Entries.Should().ContainSingle();
        var entry = audit.Entries[0];
        entry.Action.Should().Be("LoginFailed");
        entry.Entity.Should().Be("User");
        entry.Diff.Should().Contain("10.0.0.1").And.Contain(AuthErrors.InvalidCredentials.Code);
        entry.Diff.Should().NotContain("user@fixedfy.test").And.NotContain("Secret123!");
    }

    /// <summary>
    /// S02 + H7 (spec 003): login fallido con usuario conocido ⇒ audit con actor y tenant
    /// derivados de la MEMBERSHIP resuelta (ola 2, F-02: el agregado User ya no lleva tenant).
    /// </summary>
    [Fact]
    public async Task AuditingBehavior_LoginFailedKnownUser_WritesActorAndMembershipTenant()
    {
        var audit = new RecordingAuditLogger();
        var membershipTenant = Guid.NewGuid();
        var user = TestUsers.CreateUser(clock: _clock);
        var behavior = CreateLoginBehavior(
            audit,
            new InMemoryUserRepository(user),
            TestMemberships.Active(membershipTenant));

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "WrongPass123!", "10.0.0.1", "test-agent"),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials)),
            default);

        audit.Entries.Should().ContainSingle();
        var entry = audit.Entries[0];
        entry.Action.Should().Be("LoginFailed");
        entry.ActorId.Should().Be(user.Id.Value);
        entry.TenantId.Should().Be(membershipTenant);
        entry.EntityId.Should().Be(user.Id.Value.ToString());
    }

    /// <summary>
    /// S02 + H7: usuario existente SIN membership usable ⇒ audit con actor pero tenant null
    /// (la membership es la única fuente del tenant; ola 2: el usuario no lleva campo de tenant).
    /// </summary>
    [Fact]
    public async Task AuditingBehavior_LoginFailedKnownUserWithoutMembership_TenantNull()
    {
        var audit = new RecordingAuditLogger();
        var user = TestUsers.CreateUser(clock: _clock);
        var behavior = CreateLoginBehavior(audit, new InMemoryUserRepository(user), membership: null);

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "WrongPass123!", "10.0.0.1", "test-agent"),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials)),
            default);

        audit.Entries.Should().ContainSingle();
        audit.Entries[0].ActorId.Should().Be(user.Id.Value);
        audit.Entries[0].TenantId.Should().BeNull();
    }

    /// <summary>S02: para un email inexistente el audit NO delata la existencia (actor null).</summary>
    [Fact]
    public async Task AuditingBehavior_LoginFailedUnknownEmail_NullActorAndTenant()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateLoginBehavior(audit, new InMemoryUserRepository(), membership: null);

        await behavior.Handle(
            new LoginCommand("missing@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials)),
            default);

        audit.Entries.Should().ContainSingle();
        var entry = audit.Entries[0];
        entry.ActorId.Should().BeNull();
        entry.TenantId.Should().BeNull();
        entry.EntityId.Should().BeNull();
    }

    /// <summary>
    /// CO-011 (tarea 8.5) + S-3 (AUD-01): el diff persistido nunca supera el límite de la
    /// columna y, tras el recorte, sigue siendo JSON VÁLIDO y conservando los campos cortos
    /// (el corte a ciegas del documento podía dejarlo no parseable).
    /// </summary>
    [Fact]
    public async Task AuditingBehavior_OverlongMetadata_TruncatesDiffStayingValidJson()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateLoginBehavior(audit, new InMemoryUserRepository(), membership: null);

        await behavior.Handle(
            new LoginCommand("missing@fixedfy.test", "Secret123!", "10.0.0.1", new string('x', 3000)),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials)),
            default);

        audit.Entries.Should().ContainSingle();
        var entry = audit.Entries[0];
        entry.Diff!.Length.Should().BeLessOrEqualTo(AuditingBehavior<LoginCommand, Result<AuthTokens>>.MaxDiffLength);

        // S-3: el valor persistido se PARSEA como JSON (JsonDocument no lanza) y conserva el
        // campo corto completo: solo se capan los valores de texto desbordados.
        using var document = JsonDocument.Parse(entry.Diff!);
        document.RootElement.GetProperty("ip").GetString().Should().Be("10.0.0.1");
        document.RootElement.GetProperty("failureReason").GetString().Should().Be(AuthErrors.InvalidCredentials.Code);
        document.RootElement.GetProperty("userAgent").GetString()!.Length.Should().BeLessOrEqualTo(512);
    }

    /// <summary>S-3 (AUD-01): el userAgent capado conserva el contenido real (no un marcador)
    /// cuando el capado por campo basta para entrar en el límite de columna.</summary>
    [Fact]
    public async Task AuditingBehavior_OverlongMetadata_CapsLongValuesWithoutDiscardingThem()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateLoginBehavior(audit, new InMemoryUserRepository(), membership: null);
        var userAgent = new string('x', 3000);

        await behavior.Handle(
            new LoginCommand("missing@fixedfy.test", "Secret123!", "10.0.0.1", userAgent),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials)),
            default);

        var entry = audit.Entries.Single();
        entry.Diff.Should().Contain(userAgent[..512]); // prefijo del valor capado, con contenido
        entry.Diff.Should().NotContain(new string('x', 513)); // y nunca por encima del tope
    }

    [Fact]
    public async Task AuditingBehavior_LoginSuccess_WritesAuditLog()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateLoginBehavior(audit, new InMemoryUserRepository(), membership: null);
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var response = Result.Success(new AuthTokens(
            userId, tenantId, "access", _clock.UtcNow.AddMinutes(15), "refresh", _clock.UtcNow.AddDays(7)));

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"),
            () => Task.FromResult(response),
            default);

        audit.Entries.Should().ContainSingle();
        audit.Entries[0].Action.Should().Be("LoginSuccess");
        audit.Entries[0].ActorId.Should().Be(userId);
        audit.Entries[0].TenantId.Should().Be(tenantId);
    }

    [Fact]
    public async Task AuditingBehavior_NonAuthRequest_DoesNotWrite()
    {
        var audit = new RecordingAuditLogger();
        var behavior = new AuditingBehavior<FakeRequest, Result>(
            audit, new InMemoryUserRepository(), new FakeMembershipResolver(null), _clock);

        await behavior.Handle(new FakeRequest(), () => Task.FromResult(Result.Success()), default);

        audit.Entries.Should().BeEmpty();
    }

    private sealed record FakeRequest : Fixedfy.Application.Messaging.ICommand<Result>;
}
