using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Notification.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Notification.Tests;

/// <summary>
/// Reglas del agregado <see cref="Notification"/> (spec 009 §5): fábricas por (evento × canal)
/// —in-app nace Sent, email nace Pending (decisión T1)— y máquina de estados de entrega
/// (Pending → Sent | Failed; Failed → Sent | Dead con 3 fallos; MarkRead idempotente;
/// Sent/Dead terminales → transiciones inválidas).
/// </summary>
public class NotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid Organization = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Recipient = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Incident = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static NotificationId Id() => NotificationId.From(Guid.NewGuid());
    private static OrganizationId Org() => OrganizationId.From(Organization);
    private static UserId User() => UserId.From(Recipient);
    private static IDateTimeProvider Clock(DateTimeOffset at) => new TestClock(at);

    // ------------------------------------------------------------------
    // Fábricas (evento × canal) — decisión T1 documentada.
    // ------------------------------------------------------------------

    [Fact]
    public void ForIncidentCreated_InAppIsBornSentWithReference()
    {
        var notification = Notification.ForIncidentCreated(
            Id(), Org(), User(), Incident, "INC-000001", Now, Clock(Now));

        notification.Status.Should().Be(NotificationStatus.Sent); // entrega local: nace entregada
        notification.Channel.Should().Be(NotificationChannel.InApp);
        notification.Type.Should().Be(NotificationType.IncidentCreated);
        notification.SentAt.Should().Be(Now);
        notification.ReadAt.Should().BeNull();
        notification.Attempts.Should().Be(0);
        notification.IncidentId.Should().Be(Incident);
        notification.PayloadRef.Should().Be("INC-000001"); // único evento con reference
        notification.IsUnread.Should().BeTrue();
    }

    [Fact]
    public void ForIncidentAssigned_CreatesIndependentRowsPerChannel()
    {
        var inApp = Notification.ForIncidentAssignedInApp(Id(), Org(), User(), Incident, Now, Clock(Now));
        var email = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        inApp.Status.Should().Be(NotificationStatus.Sent);
        inApp.Channel.Should().Be(NotificationChannel.InApp);
        inApp.SentAt.Should().Be(Now);

        email.Status.Should().Be(NotificationStatus.Pending); // el email lo entrega T2
        email.Channel.Should().Be(NotificationChannel.Email);
        email.SentAt.Should().BeNull();
    }

    [Fact]
    public void ForIncidentStateResolvedInApp_IsBornSentWithoutPayloadRef()
    {
        var notification = Notification.ForIncidentStateResolvedInApp(
            Id(), Org(), User(), Incident, Now, Clock(Now));

        notification.Type.Should().Be(NotificationType.IncidentStateResolved);
        notification.Status.Should().Be(NotificationStatus.Sent);
        notification.PayloadRef.Should().BeNull(); // StateChanged no lleva reference (spec §5)
    }

    [Fact]
    public void ForIncidentStateRejectedInApp_IsBornSentWithReservedType()
    {
        var notification = Notification.ForIncidentStateRejectedInApp(
            Id(), Org(), User(), Incident, Now, Clock(Now));

        notification.Type.Should().Be(NotificationType.IncidentStateRejected);
        notification.Status.Should().Be(NotificationStatus.Sent);
    }

    [Fact]
    public void ForIncidentCommentedInApp_IsBornSentWithoutBodyNorReference()
    {
        var notification = Notification.ForIncidentCommentedInApp(
            Id(), Org(), User(), Incident, Now, Clock(Now));

        notification.Type.Should().Be(NotificationType.IncidentCommented);
        notification.Status.Should().Be(NotificationStatus.Sent);
        notification.PayloadRef.Should().BeNull(); // sin cuerpo ni reference: sin PII
    }

    [Fact]
    public void ForIncidentAttachmentAddedInApp_IsBornSent()
    {
        var notification = Notification.ForIncidentAttachmentAddedInApp(
            Id(), Org(), User(), Incident, Now, Clock(Now));

        notification.Type.Should().Be(NotificationType.IncidentAttachmentAdded);
        notification.Status.Should().Be(NotificationStatus.Sent);
        notification.PayloadRef.Should().BeNull(); // sin nombre de fichero: sin PII
    }

    [Fact]
    public void Factory_EmptyOrganization_Throws()
    {
        var act = () => Notification.ForIncidentAssignedInApp(
            Id(), OrganizationId.From(Guid.Empty), User(), Incident, Now, Clock(Now));

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Factory_EmptyRecipient_Throws()
    {
        var act = () => Notification.ForIncidentAssignedInApp(
            Id(), Org(), UserId.From(Guid.Empty), Incident, Now, Clock(Now));

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Factory_EmptyIncidentId_IsStoredAsNull()
    {
        var notification = Notification.ForIncidentAssignedInApp(
            Id(), Org(), User(), Guid.Empty, Now, Clock(Now));

        notification.IncidentId.Should().BeNull();
    }

    [Fact]
    public void Factory_BlankReference_IsStoredAsNull()
    {
        var notification = Notification.ForIncidentCreated(
            Id(), Org(), User(), Incident, "   ", Now, Clock(Now));

        notification.PayloadRef.Should().BeNull();
    }

    // ------------------------------------------------------------------
    // MarkSent — Pending/Failed → Sent; Sent/Dead terminales.
    // ------------------------------------------------------------------

    [Fact]
    public void MarkSent_PendingEmail_SentWithSentAt()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkSent(Later);

        result.IsSuccess.Should().BeTrue();
        notification.Status.Should().Be(NotificationStatus.Sent);
        notification.SentAt.Should().Be(Later);
        notification.Attempts.Should().Be(0);
    }

    [Fact]
    public void MarkSent_AlreadySent_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkSent(Later);

        var result = notification.MarkSent(Later);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
        notification.SentAt.Should().Be(Later); // la primera marca se conserva
    }

    [Fact]
    public void MarkSent_AfterFailedRetry_SucceedsAndKeepsAttemptsHistory()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkFailed("Smtp.Timeout", Now);

        var result = notification.MarkSent(Later);

        result.IsSuccess.Should().BeTrue();
        notification.Status.Should().Be(NotificationStatus.Sent);
        notification.Attempts.Should().Be(1); // histórico conservado
        notification.LastErrorCode.Should().Be("Smtp.Timeout");
    }

    [Fact]
    public void MarkSent_Dead_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkFailed("Smtp.Timeout", Now);
        notification.MarkFailed("Smtp.Timeout", Now);
        notification.MarkFailed("Smtp.Timeout", Now); // 3er fallo → Dead

        var result = notification.MarkSent(Later);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
        notification.Status.Should().Be(NotificationStatus.Dead);
    }

    // ------------------------------------------------------------------
    // MarkFailed — Attempts++, 3er fallo → Dead (US-3), códigos sin PII.
    // ------------------------------------------------------------------

    [Fact]
    public void MarkFailed_PendingEmail_FirstFailure_FailedWithAttemptsOne()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkFailed("Smtp.SendFailed", Now);

        result.IsSuccess.Should().BeTrue();
        notification.Status.Should().Be(NotificationStatus.Failed);
        notification.Attempts.Should().Be(1);
        notification.LastErrorCode.Should().Be("Smtp.SendFailed");
    }

    [Fact]
    public void MarkFailed_ThirdAttempt_TransitionsToDead()
    {
        // US-3: "con 3 fallos → Status=Dead (DLQ)". El 3er MarkFailed marca la transición.
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkFailed("Smtp.Timeout", Now);
        notification.MarkFailed("Smtp.Timeout", Now);

        var result = notification.MarkFailed("Smtp.Timeout", Now);

        result.IsSuccess.Should().BeTrue();
        notification.Status.Should().Be(NotificationStatus.Dead);
        notification.Attempts.Should().Be(Notification.MaxAttempts);
        notification.LastErrorCode.Should().Be("Smtp.Timeout");
    }

    [Fact]
    public void MarkFailed_Sent_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkSent(Later);

        var result = notification.MarkFailed("Smtp.Timeout", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
        notification.Attempts.Should().Be(0);
    }

    [Fact]
    public void MarkFailed_Dead_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkFailed("Smtp.Timeout", Now);
        notification.MarkFailed("Smtp.Timeout", Now);
        notification.MarkFailed("Smtp.Timeout", Now);

        var result = notification.MarkFailed("Smtp.Timeout", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
        notification.Attempts.Should().Be(Notification.MaxAttempts);
    }

    [Fact]
    public void MarkFailed_EmptyCode_FailsAsInvalidErrorCode()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkFailed("   ", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidErrorCode");
        notification.Attempts.Should().Be(0);
    }

    [Fact]
    public void MarkFailed_CodeIsTrimmed()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        notification.MarkFailed("  Smtp.Timeout  ", Now);

        notification.LastErrorCode.Should().Be("Smtp.Timeout");
    }

    // ------------------------------------------------------------------
    // MarkDead — purga operativa; Sent/Dead protegidos.
    // ------------------------------------------------------------------

    [Fact]
    public void MarkDead_FromFailed_Succeeds()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkFailed("Smtp.Timeout", Now);

        var result = notification.MarkDead();

        result.IsSuccess.Should().BeTrue();
        notification.Status.Should().Be(NotificationStatus.Dead);
    }

    [Fact]
    public void MarkDead_FromPending_Succeeds()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkDead();

        result.IsSuccess.Should().BeTrue();
        notification.Status.Should().Be(NotificationStatus.Dead);
    }

    [Fact]
    public void MarkDead_Sent_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedInApp(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkDead();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
        notification.Status.Should().Be(NotificationStatus.Sent);
    }

    [Fact]
    public void MarkDead_AlreadyDead_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkDead();

        var result = notification.MarkDead();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
    }

    // ------------------------------------------------------------------
    // MarkRead — idempotente (US-4); solo Sent in-app.
    // ------------------------------------------------------------------

    [Fact]
    public void MarkRead_SentInApp_StampsReadAt()
    {
        var notification = Notification.ForIncidentAssignedInApp(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkRead(Later);

        result.IsSuccess.Should().BeTrue();
        notification.ReadAt.Should().Be(Later);
        notification.IsUnread.Should().BeFalse();
        notification.Status.Should().Be(NotificationStatus.Sent); // la lectura NO es estado
    }

    [Fact]
    public void MarkRead_SecondCall_IsNoOpSuccessWithOriginalStamp()
    {
        var notification = Notification.ForIncidentAssignedInApp(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkRead(Later);

        var result = notification.MarkRead(Later.AddHours(1));

        result.IsSuccess.Should().BeTrue(); // idempotente: "ya leída → 204"
        notification.ReadAt.Should().Be(Later); // la PRIMERA marca se conserva (no-op)
    }

    [Fact]
    public void MarkRead_EmailDelivered_StillFailsBecauseChannelIsNotInApp()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));
        notification.MarkSent(Later);

        var result = notification.MarkRead(Later);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
    }

    [Fact]
    public void MarkRead_PendingEmail_FailsAsInvalidTransition()
    {
        var notification = Notification.ForIncidentAssignedEmail(Id(), Org(), User(), Incident, Now, Clock(Now));

        var result = notification.MarkRead(Later);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Notification.InvalidTransition");
    }
}
