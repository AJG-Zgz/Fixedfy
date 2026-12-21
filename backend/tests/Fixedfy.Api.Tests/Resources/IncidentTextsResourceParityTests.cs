using System.Xml.Linq;

namespace Fixedfy.Api.Tests.Resources;

/// <summary>
/// Puerta de traducción de los detalles de error de las INCIDENCIAS de Ticketing (spec 006, §8;
/// AGENTS.md §8): el neutral inglés (<c>IncidentTexts.resx</c>) y su <c>es-ES</c> deben tener
/// EXACTAMENTE las mismas claves, con valores no vacíos y sin información técnica ni PII. Las
/// ACCIONES de auditoría (<c>IncidentCreated</c>) NO se localizan y por eso NO son claves de este
/// recurso. Los 400 de forma (<c>ValidationFailed</c>) y los 500 de defecto
/// (<c>ReferenceConflict</c>/<c>Reference.Counter*</c>) tampoco llevan <c>detail</c> propio.
/// </summary>
public sealed class IncidentTextsResourceParityTests
{
    private static readonly string[] ExpectedKeys =
    [
        // Spec 006 §8.
        "InvalidCategory",
        "InvalidPriority",
        "IncidentNotFound",
        // Spec 007 §8 (ciclo de vida): 409/422 + autorización (403) + forma defensiva (400).
        "InvalidTransition",
        "AlreadyAssigned",
        "InvalidAssignee",
        "EmptyAgentPool",
        "TransitionForbidden",
        "AssignForbidden",
        "InternalCommentForbidden",
        "InvalidTargetStatus",
    ];

    private static readonly string[] ResourceFiles =
    [
        "IncidentTexts.resx",
        "IncidentTexts.es-ES.resx",
    ];

    [Fact]
    public void IncidentTexts_SpanishAndNeutral_HaveTheExpectedSameKeys()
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
    public void IncidentTexts_EveryCulture_HasNonEmptyValues()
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
    public void IncidentTexts_Values_AreUserFacingOnly()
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
        Assert.True(File.Exists(path), $"Falta el recurso de incidencias localizado: {path}");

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
