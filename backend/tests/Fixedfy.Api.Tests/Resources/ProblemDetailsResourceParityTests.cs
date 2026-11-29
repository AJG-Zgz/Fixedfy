using System.Xml.Linq;

namespace Fixedfy.Api.Tests.Resources;

/// <summary>
/// Puerta de traducción del backend (AGENTS.md §8): los mensajes genéricos de ProblemDetails viven
/// en <c>.resx</c> con un neutral en inglés y su <c>es-ES</c>, con el MISMO set de claves. Un texto
/// ausente en una cultura significaría títulos de error mezclados o la clave sin traducir llegando
/// al cliente. (tarea 2.7)
/// </summary>
public sealed class ProblemDetailsResourceParityTests
{
    private static readonly string[] ExpectedKeys =
    [
        "problem.validation.title",
        "problem.validation.detail",
        "problem.authentication.title",
        "problem.authentication.detail",
        "problem.forbidden.title",
        "problem.forbidden.detail",
        "problem.not-found.title",
        "problem.not-found.detail",
        "problem.conflict.title",
        "problem.conflict.detail",
        "problem.domain-rule.title",
        "problem.domain-rule.detail",
        "problem.internal.title",
        "problem.internal.detail",
    ];

    [Fact]
    public void ProblemDetailsResources_SpanishAndNeutral_HaveTheSameKeys()
    {
        var neutral = ReadResource("ProblemDetailsMessages.resx");
        var spanish = ReadResource("ProblemDetailsMessages.es-ES.resx");

        Assert.Equal(
            neutral.Keys.OrderBy(key => key, StringComparer.Ordinal),
            spanish.Keys.OrderBy(key => key, StringComparer.Ordinal));

        // Y el set declarado es exactamente el contrato de códigos de error de spec 001 §4 + 500.
        Assert.Equal(
            ExpectedKeys.OrderBy(key => key, StringComparer.Ordinal),
            neutral.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public void ProblemDetailsResources_EveryCulture_HasNonEmptyValues()
    {
        foreach (var file in new[] { "ProblemDetailsMessages.resx", "ProblemDetailsMessages.es-ES.resx" })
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
    /// Defensas de la regla OWASP/ASVS: un título descriptivo no puede contener tipo de excepción,
    /// ruta, pila o clave de configuración. Se comprueba en la fuente, no solo en la respuesta.
    /// </summary>
    [Fact]
    public void ProblemDetailsResources_TitlesAndDetails_AreUserFacingOnly()
    {
        foreach (var file in new[] { "ProblemDetailsMessages.resx", "ProblemDetailsMessages.es-ES.resx" })
        {
            foreach (var (key, value) in ReadResource(file))
            {
                Assert.DoesNotContain("Exception", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Stack", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("password", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("connection", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("/", value, StringComparison.Ordinal);
                Assert.DoesNotContain("\\", value, StringComparison.Ordinal);
                Assert.False(value.Contains('<'), $"{file}:{key} contiene marcado.");
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ReadResource(string fileName)
    {
        var path = Path.Combine(FindBackendRoot(), "src", "Fixedfy.Api", "Resources", fileName);
        Assert.True(File.Exists(path), $"Falta el recurso de errores localizados: {path}");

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
