using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Behaviors;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Common;
using FluentAssertions;

namespace Fixedfy.Application.Identity.Tests;

public class AuditingBehaviorTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task AuditingBehavior_LoginFailed_WritesAuditLog()
    {
        var audit = new RecordingAuditLogger();
        var behavior = new AuditingBehavior<LoginCommand, Result<AuthTokens>>(audit, _clock);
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

    [Fact]
    public async Task AuditingBehavior_LoginSuccess_WritesAuditLog()
    {
        var audit = new RecordingAuditLogger();
        var behavior = new AuditingBehavior<LoginCommand, Result<AuthTokens>>(audit, _clock);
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
        var behavior = new AuditingBehavior<FakeRequest, Result>(audit, _clock);

        await behavior.Handle(new FakeRequest(), () => Task.FromResult(Result.Success()), default);

        audit.Entries.Should().BeEmpty();
    }

    private sealed record FakeRequest : Fixedfy.Application.Messaging.ICommand<Result>;
}
