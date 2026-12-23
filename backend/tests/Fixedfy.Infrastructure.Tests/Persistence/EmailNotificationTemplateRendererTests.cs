using Fixedfy.Domain.Notification.ValueObjects;
using Fixedfy.Infrastructure.Notifications;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 009/T2 offline: el renderer de plantillas email i18n
/// (<see cref="EmailNotificationTemplateRenderer"/>). Cubre el catálogo cerrado (solo
/// IncidentAssigned viaja por email — D2), el idioma por allowlist es/en con default es
/// (AGENTS §8), el placeholder <c>{reference}</c> (dato sin PII) y el fallo explícito de un
/// tipo sin plantilla (que el runner traduce a <c>EmailDelivery.TemplateMissing</c>).
/// </summary>
public sealed class EmailNotificationTemplateRendererTests
{
    private readonly EmailNotificationTemplateRenderer _renderer = new();

    [Fact]
    public void Render_Spanish_ProducesSubjectAndBodyWithReference()
    {
        var (subject, body) = _renderer.Render(
            NotificationType.IncidentAssigned, "es", "INC-000042");

        Assert.Equal("Asignación de incidencia INC-000042", subject);
        Assert.Contains("INC-000042", body, StringComparison.Ordinal);
        Assert.DoesNotContain("{reference}", body, StringComparison.Ordinal);
        Assert.DoesNotContain("{reference}", subject, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_English_ProducesSubjectAndBodyWithReference()
    {
        var (subject, body) = _renderer.Render(
            NotificationType.IncidentAssigned, "en", "INC-000042");

        Assert.Equal("Incident INC-000042 assigned to you", subject);
        Assert.Contains("INC-000042", body, StringComparison.Ordinal);
        Assert.DoesNotContain("{reference}", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("fr")]
    [InlineData("de-DE")]
    public void Render_UnknownOrEmptyLanguage_FallsBackToSpanishDefault(string? language)
    {
        var (subject, _) = _renderer.Render(
            NotificationType.IncidentAssigned, language!, "INC-000001");

        // Default ES (AGENTS §8): cualquier valor fuera de la allowlist es/en pliega a es —
        // jamás un fallo de entrega por i18n.
        Assert.Equal("Asignación de incidencia INC-000001", subject);
    }

    [Fact]
    public void Render_InAppOnlyType_FailsExplicitly_TechnicalMessageWithoutPayload()
    {
        // Los tipos in-app (comentario, adjunto, estado, creación) NO tienen plantilla email
        // (D2): una fila de email con ellos es dato corrupto → error de configuración explícito.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            _renderer.Render(NotificationType.IncidentCommented, "es", "INC-000001"));

        Assert.Contains("IncidentCommented", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("INC-000001", exception.Message, StringComparison.Ordinal);
    }
}
