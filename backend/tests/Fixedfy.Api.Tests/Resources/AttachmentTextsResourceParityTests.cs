using System.Xml.Linq;

namespace Fixedfy.Api.Tests.Resources;

/// <summary>
/// Puerta de traducción de los detalles de error de los ADJUNTOS de Ticketing (spec 008, §8;
/// AGENTS.md §8): el neutral inglés (<c>AttachmentTexts.resx</c>) y su <c>es-ES</c> deben tener
/// EXACTAMENTE las mismas claves, con valores no vacíos y sin información técnica ni PII. Las
/// ACCIONES de auditoría (<c>IncidentAttachmentAdded</c>) NO se localizan y por eso NO son claves
/// de este recurso. Los 400 de forma (defensivo <c>Attachment.InvalidContent</c> y los VOs
/// <c>AttachmentFileName.*</c>) tampoco llevan <c>detail</c> propio (patrón de 005/006/007).
/// </summary>
public sealed class AttachmentTextsResourceParityTests
{
    private static readonly string[] ExpectedKeys =
    [
        // Spec 008 §8 (4 claves): 413/415/422 + autorización (403).
        "AttachmentTooLarge",
        "AttachmentInvalidType",
        "AttachmentInvalidSize",
        "UploadForbidden",
    ];

    private static readonly string[] ResourceFiles =
    [
        "AttachmentTexts.resx",
        "AttachmentTexts.es-ES.resx",
    ];

    [Fact]
    public void AttachmentTexts_SpanishAndNeutral_HaveTheExpectedSameKeys()
    {
        var neutral = ReadResource(ResourceFiles[0]);
        var spanish = ReadResource(ResourceFiles[1]);

        Assert.Equal(
            neutral.Keys.OrderBy(key => key, StringComparer.Ordinal),
            spanish.Keys.OrderBy(key => key, StringComparer.Ordinal));

        Assert.Equal(
            ExpectedKeys.OrderBy(key => key, StringComparer.Ordinal),
            neutral.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public void AttachmentTexts_EveryCulture_HasNonEmptyValues()
    {
        foreach (var file in ResourceFiles)
        {
            foreach (var (key, value) in ReadResource(file))
            {
                Assert.False(
                    string.IsNullOrWhiteSpace(value),
                    $"El recurso «{key}» de «{file}» está vacío: se serviría un mensaje de error sin texto.");
            }
        }
    }

    /// <summary>
    /// OWASP/ASVS: el texto de usuario no revela tipo de excepción, pila, credenciales ni rutas
    /// internas. Se comprueba en la fuente, no solo en la respuesta.
    /// </summary>
    [Fact]
    public void AttachmentTexts_Values_AreUserFacingOnly()
    {
        foreach (var file in ResourceFiles)
        {
            foreach (var (key, value) in ReadResource(file))
            {
                Assert.DoesNotContain("Exception", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Stack", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Counter", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("/", value, StringComparison.Ordinal);
                Assert.DoesNotContain("\\", value, StringComparison.Ordinal);
                Assert.False(value.Contains('<'), $"{file}:{key} contiene marcado.");
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ReadResource(string fileName)
    {
        var path = Path.Combine(FindBackendRoot(), "src", "Fixedfy.Api", "Resources", fileName);
        Assert.True(File.Exists(path), $"Falta el recurso de adjuntos localizado: {path}");

        var document = XDocument.Parse(File.ReadAllText(path));
        var entries = document.Root?.Elements("data") ?? Enumerable.Empty<XElement>();

        return entries
            .Select(element => (
                Name: element.Attribute("name")?.Value,
                Value: element.Element("value")?.Value))
            .Where(entry => entry.Name is not null)
            .ToDictionary(entry => entry.Name!, entry => entry.Value ?? string.Empty);
    }

    private static string FindBackendRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Fixedfy.sln")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "No se encontró backend/Fixedfy.sln subiendo desde el directorio de pruebas.");
    }
}
