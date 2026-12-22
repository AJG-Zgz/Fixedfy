using Fixedfy.Application.Notification.Commands;
using Fixedfy.Application.Notification.Queries;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Fixedfy.Application.Notification.Tests.Commands;

/// <summary>
/// Validadores FluentValidation de forma del contexto Notification (AGENTS §13): la Api (T3)
/// responde 400 ANTES de llegar al handler. Los códigos de negocio (NotFound/InvalidTransition)
/// NO viven aquí. Patrón de los validators tests de 006-008 (TestHelper).
/// </summary>
public class NotificationValidatorsTests
{
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid NotificationId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    // ------------------------------------------------------------------ MarkNotificationRead

    [Fact]
    public void MarkNotificationReadValidator_EmptyActor_IsInvalid()
    {
        var validator = new MarkNotificationReadCommandValidator();
        var result = validator.TestValidate(new MarkNotificationReadCommand(Guid.Empty, NotificationId));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Fact]
    public void MarkNotificationReadValidator_EmptyNotificationId_IsInvalid()
    {
        var validator = new MarkNotificationReadCommandValidator();
        var result = validator.TestValidate(new MarkNotificationReadCommand(Actor, Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.NotificationId);
    }

    [Fact]
    public void MarkNotificationReadValidator_ValidCommand_IsValid()
    {
        var validator = new MarkNotificationReadCommandValidator();
        var result = validator.TestValidate(new MarkNotificationReadCommand(Actor, NotificationId));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ ListNotifications

    [Fact]
    public void ListNotificationsValidator_EmptyActor_IsInvalid()
    {
        var validator = new ListNotificationsQueryValidator();
        var result = validator.TestValidate(new ListNotificationsQuery(Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void ListNotificationsValidator_PageOutOfRange_IsInvalid(int page)
    {
        var validator = new ListNotificationsQueryValidator();
        var result = validator.TestValidate(new ListNotificationsQuery(Actor, Unread: null, Page: page, PageSize: 20));
        result.ShouldHaveValidationErrorFor(x => x.Page);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-1)]
    public void ListNotificationsValidator_PageSizeOutOfRange_IsInvalid(int pageSize)
    {
        var validator = new ListNotificationsQueryValidator();
        var result = validator.TestValidate(new ListNotificationsQuery(Actor, Unread: null, Page: 1, PageSize: pageSize));
        result.ShouldHaveValidationErrorFor(x => x.PageSize);
    }

    [Fact]
    public void ListNotificationsValidator_ValidCommand_IsValid()
    {
        var validator = new ListNotificationsQueryValidator();
        var result = validator.TestValidate(new ListNotificationsQuery(Actor, Unread: true, Page: 1, PageSize: 100));
        result.IsValid.Should().BeTrue();
    }

    // ------------------------------------------------------------------ GetUnreadCount

    [Fact]
    public void GetUnreadCountValidator_EmptyActor_IsInvalid()
    {
        var validator = new GetUnreadCountQueryValidator();
        var result = validator.TestValidate(new GetUnreadCountQuery(Guid.Empty));
        result.ShouldHaveValidationErrorFor(x => x.ActorId);
    }

    [Fact]
    public void GetUnreadCountValidator_ValidQuery_IsValid()
    {
        var validator = new GetUnreadCountQueryValidator();
        var result = validator.TestValidate(new GetUnreadCountQuery(Actor));
        result.IsValid.Should().BeTrue();
    }
}
