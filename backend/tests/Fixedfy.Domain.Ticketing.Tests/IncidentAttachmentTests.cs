using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests de adjuntos de la raíz <c>Incident</c> (spec 008, T1; US-1 en Domain): hija
/// <see cref="Attachment"/> creada SOLO vía raíz, guard D2 en <see cref="IncidentStatus.Closed"/>
/// (mismo código <c>Incident.InvalidTransition</c> que D8-007), forma de los VOs
/// (propagación de errores) y límite de tamaño (D3: 10 MB exactos permitidos), con el
/// evento <see cref="IncidentAttachmentAdded"/> de campos exactos (sin nombre ni
/// content-type, D9).
/// </summary>
public class IncidentAttachmentTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly OrganizationId Organization = OrganizationId.From(Guid.NewGuid());
    private static readonly CategoryId Category = CategoryId.From(Guid.NewGuid());
    private static readonly PriorityId Priority = PriorityId.From(Guid.NewGuid());
    private static readonly ActorId Reporter = ActorId.From(Guid.NewGuid());
    private static readonly ActorId Agent = ActorId.From(Guid.NewGuid());

    private const string ValidKey = "8f3c1e4a2b7d49f0b1a2c3d4e5f6a7b8";
    private const string ValidFileName = "informe-2026.pdf";
    private const string ValidContentType = StoredContentType.ApplicationPdf;
    private const long ValidSizeBytes = 2 * 1024 * 1024; // 2 MB (US-1)

    /// <summary>Incidente llevado al estado indicado con el perfil completo (Agent/Admin), eventos de preparación limpiados.</summary>
    private static Incident NewIncidentIn(string status)
    {
        var createResult = Incident.Create(Organization, "INC-000001", "Impresora atascada", "## Pasos", Category, Priority, Reporter, Clock);
        createResult.IsSuccess.Should().BeTrue();
        var incident = createResult.Value;

        if (status != IncidentStatus.OpenValue)
        {
            incident.TransitionTo(IncidentStatus.InProgress, true, true, Agent, Clock).IsSuccess.Should().BeTrue();
            if (status != IncidentStatus.InProgressValue)
            {
                incident.TransitionTo(IncidentStatus.Resolved, true, true, Agent, Clock).IsSuccess.Should().BeTrue();
                if (status != IncidentStatus.ResolvedValue)
                {
                    incident.TransitionTo(IncidentStatus.Closed, true, true, Agent, Clock).IsSuccess.Should().BeTrue();
                }
            }
        }

        incident.ClearDomainEvents(); // aislamos los eventos de la operación bajo test
        return incident;
    }

    // ========================================================== US-1: Añadir adjunto (D2/D4/D9)

    [Fact]
    public void Incident_AddAttachment_OnOpen_AddsChildViaRootAndEmitsExactEvent()
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, "  " + ValidFileName + "  ", "APPLICATION/PDF", ValidSizeBytes, Reporter, Clock);

        result.IsSuccess.Should().BeTrue();
        var attachment = result.Value;
        attachment.Id.Value.Should().NotBeEmpty();
        attachment.StorageKey.Value.Should().Be(ValidKey); // la clave no se recorta más allá de la forma
        attachment.FileName.Value.Should().Be(ValidFileName); // nombre recortado (D8: saneado de Application)
        attachment.ContentType.Value.Should().Be(ValidContentType); // canónico en minúsculas
        attachment.SizeBytes.Should().Be(ValidSizeBytes);
        attachment.UploadedBy.Should().Be(Reporter);
        attachment.CreatedAt.Should().Be(Clock.UtcNow);

        incident.Attachments.Should().ContainSingle().Which.Should().Be(attachment); // hija visible solo por la raíz
        incident.UpdatedAt.Should().Be(Clock.UtcNow);
        incident.Status.Should().Be(IncidentStatus.Open); // añadir adjunto NO cambia el estado

        var added = incident.DomainEvents.OfType<IncidentAttachmentAdded>().Should().ContainSingle().Subject;
        added.IncidentId.Should().Be(incident.Id);
        added.OrganizationId.Should().Be(Organization);
        added.AttachmentId.Should().Be(attachment.Id);
        added.SizeBytes.Should().Be(ValidSizeBytes);
        added.ActorId.Should().Be(Reporter);
        added.OccurredAt.Should().Be(Clock.UtcNow);
        incident.DomainEvents.Should().HaveCount(1); // sin nombre ni content-type (D9, sin PII)
    }

    [Fact]
    public void Incident_AddAttachment_OnInProgress_IsAllowed()
    {
        // D2: adjuntar permitido en Open/InProgress/Resolved; solo se bloquea en Closed.
        var incident = NewIncidentIn(IncidentStatus.InProgressValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, ValidSizeBytes, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Attachments.Should().ContainSingle();
        incident.Status.Should().Be(IncidentStatus.InProgress);
        incident.DomainEvents.OfType<IncidentAttachmentAdded>().Should().ContainSingle();
    }

    [Fact]
    public void Incident_AddAttachment_OnResolved_IsAllowed()
    {
        var incident = NewIncidentIn(IncidentStatus.ResolvedValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, ValidSizeBytes, Agent, Clock);

        result.IsSuccess.Should().BeTrue();
        incident.Attachments.Should().ContainSingle();
        incident.Status.Should().Be(IncidentStatus.Resolved);
        incident.DomainEvents.OfType<IncidentAttachmentAdded>().Should().ContainSingle();
    }

    [Fact]
    public void Incident_AddAttachment_OnClosed_ReturnsInvalidTransitionWithoutSideEffects()
    {
        // D2-008: adjuntos bloqueados en Closed — MISMO código que la máquina y comentarios de 007.
        var incident = NewIncidentIn(IncidentStatus.ClosedValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, ValidSizeBytes, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Incident.InvalidTransition");
        incident.Attachments.Should().BeEmpty(); // sin hija
        incident.DomainEvents.Should().BeEmpty(); // sin evento
    }

    [Fact]
    public void Incident_Attachments_AreExposedReadOnlyAndGrowOnlyViaRoot()
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        incident.Attachments.Should().BeAssignableTo<IReadOnlyCollection<Attachment>>();

        incident.AddAttachment("key-primero", "primero.pdf", ValidContentType, 1_024, Reporter, Clock).IsSuccess.Should().BeTrue();
        incident.AddAttachment("key-segundo", "segundo.png", StoredContentType.ImagePng, 2_048, Agent, Clock).IsSuccess.Should().BeTrue();

        incident.Attachments.Should().HaveCount(2);
        incident.Attachments.Select(a => a.FileName.Value).Should().ContainInOrder("primero.pdf", "segundo.png");
    }

    // ============================================ Propagación de forma de VOs (fail-closed)

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("att/clave")]
    [InlineData("att\\clave")]
    [InlineData("../traversal")]
    [InlineData("a..b")]
    public void Incident_AddAttachment_WithInvalidStorageKey_PropagatesVoError(string storageKey)
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(storageKey, ValidFileName, ValidContentType, ValidSizeBytes, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().StartWith("StorageKey.");
        incident.Attachments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("informe/informe.pdf")]
    [InlineData("informe\\informe.pdf")]
    [InlineData("informe\u001b.pdf")]
    [InlineData("informe..pdf")]
    public void Incident_AddAttachment_WithInvalidFileName_PropagatesVoError(string fileName)
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, fileName, ValidContentType, ValidSizeBytes, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().StartWith("AttachmentFileName.");
        incident.Attachments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("application/x-msdownload")]
    [InlineData("text/html")]
    public void Incident_AddAttachment_WithNonAllowlistedContentType_PropagatesVoError(string contentType)
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, contentType, ValidSizeBytes, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().StartWith("StoredContentType.");
        incident.Attachments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    // ================================================================ Límite de tamaño (D3)

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-10_485_760)]
    public void Incident_AddAttachment_WithNonPositiveSize_ReturnsInvalidSize(long sizeBytes)
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, sizeBytes, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.InvalidSize");
        incident.Attachments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_AddAttachment_WithExactMaxSizePlusOne_ReturnsTooLarge()
    {
        // D3: 10 MB es el límite exacto; un byte más falla con el MISMO código que el 413 de API.
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, Attachment.MaxSizeBytes + 1, Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Attachment.TooLarge");
        incident.Attachments.Should().BeEmpty();
        incident.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Incident_AddAttachment_WithExactMaxSize_Accepts()
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, Attachment.MaxSizeBytes, Reporter, Clock);

        result.IsSuccess.Should().BeTrue();
        result.Value.SizeBytes.Should().Be(Attachment.MaxSizeBytes);
        incident.Attachments.Should().ContainSingle();
    }

    [Fact]
    public void Incident_AddAttachment_MinimumValidSizeOfOne_Accepts()
    {
        var incident = NewIncidentIn(IncidentStatus.OpenValue);

        var result = incident.AddAttachment(ValidKey, ValidFileName, ValidContentType, 1, Reporter, Clock);

        result.IsSuccess.Should().BeTrue();
        result.Value.SizeBytes.Should().Be(1);
    }
}
