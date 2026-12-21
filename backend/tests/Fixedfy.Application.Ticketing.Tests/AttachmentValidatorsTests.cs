using Fixedfy.Application.Ticketing.Commands;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Application.Ticketing.Queries;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Fixedfy.Application.Ticketing.Tests;

/// <summary>
/// Validadores FluentValidation de los casos de uso de adjuntos (spec 008, §5: forma ANTES de
/// los handlers): allowlist D3 del declarado, límites del filename (≤255, réplica del VO
/// <c>AttachmentFileName</c>) y forma de la clave de storage (≤128, réplica del VO
/// <c>StorageKey</c>).
/// </summary>
public class AttachmentValidatorsTests
{
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid IncidentId = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");

    private readonly UploadIncidentAttachmentCommandValidator _upload = new();
    private readonly DownloadAttachmentQueryValidator _download = new();

    private static UploadIncidentAttachmentCommand Upload(
        string contentType = "application/pdf",
        string fileName = "informe.pdf",
        Stream? content = null) =>
        new(Actor, IncidentId, contentType, fileName,
            content ?? new MemoryStream([0x25, 0x50, 0x44, 0x46]));

    // ------------------------------------------------------------------ Upload

    [Fact]
    public void Validate_UploadWithAllowlistedType_IsValid()
    {
        _upload.Validate(Upload()).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("application/x-msdownload")]
    [InlineData("text/html")]
    [InlineData("application/pdf; charset=binary")]
    [InlineData("")]
    public void Validate_UploadWithNonAllowlistedType_IsInvalid(string contentType)
    {
        _upload.Validate(Upload(contentType: contentType)).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("APPLICATION/PDF")]
    [InlineData("Image/Png")]
    public void Validate_UploadAllowlistIsCaseInsensitive_IsValid(string contentType)
    {
        _upload.Validate(Upload(contentType: contentType)).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_UploadWithBlankFileName_IsInvalid(string fileName)
    {
        _upload.Validate(Upload(fileName: fileName)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_UploadWithOverlongFileName_IsInvalid()
    {
        var fileName = new string('a', AttachmentFileName.MaxLength + 1) + ".pdf";

        _upload.Validate(Upload(fileName: fileName)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_UploadWithNullContent_IsInvalid()
    {
        var command = new UploadIncidentAttachmentCommand(Actor, IncidentId, "application/pdf", "informe.pdf", null!);

        _upload.Validate(command).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_UploadWithEmptyIds_AreInvalid()
    {
        _upload.Validate(new UploadIncidentAttachmentCommand(Guid.Empty, IncidentId, "application/pdf", "a.pdf", null!))
            .IsValid.Should().BeFalse();
        _upload.Validate(new UploadIncidentAttachmentCommand(Actor, Guid.Empty, "application/pdf", "a.pdf", null!))
            .IsValid.Should().BeFalse();
    }

    // ------------------------------------------------------------------ Download

    [Fact]
    public void Validate_DownloadWithOpaqueKey_IsValid()
    {
        _download.Validate(new DownloadAttachmentQuery(Actor, Guid.NewGuid().ToString("N")))
            .IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_DownloadWithBlankKey_IsInvalid(string key)
    {
        _download.Validate(new DownloadAttachmentQuery(Actor, key)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_DownloadWithOverlongKey_IsInvalid()
    {
        // Réplica del VO StorageKey (≤128): una clave sobre-límite no puede existir → 404.
        var key = new string('a', StorageKey.MaxLength + 1);

        _download.Validate(new DownloadAttachmentQuery(Actor, key)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_DownloadWithEmptyActor_IsInvalid()
    {
        _download.Validate(new DownloadAttachmentQuery(Guid.Empty, "abc")).IsValid.Should().BeFalse();
    }
}
