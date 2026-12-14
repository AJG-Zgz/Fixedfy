using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Behaviors;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>
/// Auditoría de la spec 004 (H-05/H-14/S-02): <c>TwoFactorChallengeIssued</c> nunca
/// <c>LoginFailed</c>; diff de 2FA jamás con secreto/otpauth/códigos/token; columnas IP/UA con
/// recorte; el tick de retención no audita por el pipeline.
/// </summary>
public class TwoFactorAuditingBehaviorTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static AuditingBehavior<TRequest, TResponse> CreateBehavior<TRequest, TResponse>(
        RecordingAuditLogger audit,
        IUserRepository? users = null,
        IIpContext? ipContext = null)
        where TRequest : notnull
        => new(
            audit,
            users ?? new InMemoryUserRepository(),
            new FakeMembershipResolver(null),
            new FakeClock(Now),
            ipContext);

    // ------------------------------------------------------------------ H-05: login con challenge

    [Fact]
    public async Task Login_WithChallengePending_AuditsTwoFactorChallengeIssued_NeverLoginFailed()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<LoginCommand, Result<AuthTokens>>(audit);
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var challengeToken = "challenge-token-value";

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"),
            () => Task.FromResult(Result.Success(new AuthTokens(
                userId, tenantId, string.Empty, Now, string.Empty, Now,
                TwoFactorRequired: true, TwoFactorToken: challengeToken, ChallengeExpiresIn: 300))),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("TwoFactorChallengeIssued"); // jamás LoginFailed/LoginSuccess (H-05)
        entry.ActorId.Should().Be(userId);
        entry.TenantId.Should().Be(tenantId);
        entry.IpAddress.Should().Be("10.0.0.1");

        // El diff JAMÁS incluye el token del challenge (H14).
        entry.Diff.Should().NotContain(challengeToken);
        entry.Diff.Should().Contain("10.0.0.1");
    }

    [Fact]
    public async Task Login_NormalSuccess_StillAuditsLoginSuccess()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<LoginCommand, Result<AuthTokens>>(audit);

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"),
            () => Task.FromResult(Result.Success(new AuthTokens(
                Guid.NewGuid(), Guid.NewGuid(), "access", Now, "refresh", Now))),
            default);

        audit.Entries.Single().Action.Should().Be("LoginSuccess");
    }

    // ------------------------------------------------------------------ Cases de 2FA/privacidad

    [Fact]
    public async Task Setup_Success_DiffNeverContainsSecretOrOtpauth()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<BeginTwoFactorSetupCommand, Result<TwoFactorSetupStarted>>(audit);

        await behavior.Handle(
            new BeginTwoFactorSetupCommand(Guid.NewGuid(), "10.0.0.1", "agent"),
            () => Task.FromResult(Result.Success(
                new TwoFactorSetupStarted("SUPERSECRETOBASE32", "otpauth://totp/Fixedfy:x?secret=SUPERSECRETOBASE32"))),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("TwoFactorSetup");
        entry.Diff.Should().NotContain("SUPERSECRETOBASE32").And.NotContain("otpauth");
    }

    [Fact]
    public async Task Activate_Failure_AuditsFailedActionWithReason()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<ActivateTwoFactorCommand, Result<RecoveryCodesIssued>>(audit);
        var actorId = Guid.NewGuid();

        await behavior.Handle(
            new ActivateTwoFactorCommand(actorId, "999999", "10.0.0.1"),
            () => Task.FromResult(Result.Failure<RecoveryCodesIssued>(AuthErrors.TwoFactorCodeInvalid)),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("TwoFactorActivatedFailed");
        entry.ActorId.Should().Be(actorId);
        entry.Diff.Should().Contain(AuthErrors.TwoFactorCodeInvalid.Code);
    }

    [Fact]
    public async Task Verify_Failure_AuditsTwoFactorFailedAndNeverTheCode()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<VerifyTwoFactorCommand, Result<AuthTokens>>(audit);

        await behavior.Handle(
            new VerifyTwoFactorCommand("opaque-challenge-token", "999999", "10.0.0.1"),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.TwoFactorCodeInvalid)),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("TwoFactorFailed");
        entry.Diff.Should().NotContain("999999").And.NotContain("opaque-challenge-token");
    }

    [Fact]
    public async Task Verify_Success_AuditsTwoFactorLoginSuccess()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<VerifyTwoFactorCommand, Result<AuthTokens>>(audit);
        var userId = Guid.NewGuid();

        await behavior.Handle(
            new VerifyTwoFactorCommand("opaque-challenge-token", "123456", "10.0.0.1"),
            () => Task.FromResult(Result.Success(new AuthTokens(
                userId, Guid.NewGuid(), "access", Now, "refresh", Now))),
            default);

        audit.Entries.Single().Action.Should().Be("TwoFactorLoginSuccess");
    }

    [Fact]
    public async Task Delete_Success_AuditsAccountDeleted()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<DeleteMyAccountCommand, Result<DeletedAccount>>(audit);
        var actorId = Guid.NewGuid();

        await behavior.Handle(
            new DeleteMyAccountCommand(actorId, "Secret123!", IpAddress: "10.0.0.1"),
            () => Task.FromResult(Result.Success(new DeletedAccount(actorId, null))),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("AccountDeleted");
        entry.ActorId.Should().Be(actorId);
        entry.TenantId.Should().BeNull();
    }

    [Fact]
    public async Task Export_Failure_AuditsAccountExportFailed()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<ExportMyDataCommand, Result<PersonalDataExport>>(audit);

        await behavior.Handle(
            new ExportMyDataCommand(Guid.NewGuid(), "10.0.0.1"),
            () => Task.FromResult(Result.Failure<PersonalDataExport>(AuthErrors.RateLimitExceeded)),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("AccountExportFailed");
        entry.Diff.Should().Contain(AuthErrors.RateLimitExceeded.Code);
    }

    [Fact]
    public async Task RetentionTickCommand_IsNotAuditedByPipeline()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<RetentionAnonymizationTickCommand, Result<RetentionTickResult>>(audit);

        await behavior.Handle(
            new RetentionAnonymizationTickCommand(),
            () => Task.FromResult(Result.Success(new RetentionTickResult(1, 1, 0))),
            default);

        audit.Entries.Should().BeEmpty(); // H-14: la auditoría por usuario la escribe el handler
    }

    // ------------------------------------------------------------------ S-02: columnas IP/UA

    [Fact]
    public async Task CommandWithoutIp_FallsBackToIpContext()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<BeginTwoFactorSetupCommand, Result<TwoFactorSetupStarted>>(
            audit,
            ipContext: new FakeIpContext("203.0.113.9", "fallback-agent"));

        await behavior.Handle(
            new BeginTwoFactorSetupCommand(Guid.NewGuid()),
            () => Task.FromResult(Result.Success(new TwoFactorSetupStarted("S", "U"))),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.IpAddress.Should().Be("203.0.113.9");
        entry.UserAgent.Should().Be("fallback-agent");
    }

    [Fact]
    public async Task OverlongIpAndUserAgent_AreClippedToColumnLimits()
    {
        var audit = new RecordingAuditLogger();
        var behavior = CreateBehavior<BeginTwoFactorSetupCommand, Result<TwoFactorSetupStarted>>(audit);

        await behavior.Handle(
            new BeginTwoFactorSetupCommand(Guid.NewGuid(), new string('1', 80), new string('x', 3000)),
            () => Task.FromResult(Result.Success(new TwoFactorSetupStarted("S", "U"))),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.IpAddress!.Length.Should().BeLessOrEqualTo(64);
        entry.UserAgent!.Length.Should().BeLessOrEqualTo(512);
    }

    [Fact]
    public async Task SystemTickEntry_HasNullIpAndUserAgent()
    {
        // Las entradas del handler de retención se escriben sin contexto: NULL (S-02).
        var audit = new RecordingAuditLogger();
        await audit.LogAsync(new AuditLogEntry(
            null, null, "RetentionAnonymized", "User", Guid.NewGuid().ToString(), null, Now), default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.IpAddress.Should().BeNull();
        entry.UserAgent.Should().BeNull();
    }

    // ------------------------------------------------------------------ Regresión S02/CO-011 (003)

    [Fact]
    public async Task LoginFailed_KnownUser_KeepsLegacyBehavior()
    {
        var audit = new RecordingAuditLogger();
        var user = TestUsers.CreateUser(clock: new FakeClock(Now));
        var behavior = CreateBehavior<LoginCommand, Result<AuthTokens>>(
            audit,
            users: new InMemoryUserRepository(user));

        await behavior.Handle(
            new LoginCommand("user@fixedfy.test", "WrongPass1!", "10.0.0.1", "agent"),
            () => Task.FromResult(Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials)),
            default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("LoginFailed");
        entry.ActorId.Should().Be(user.Id.Value);
        entry.Diff.Should().Contain("10.0.0.1").And.NotContain("WrongPass1!");
    }
}
