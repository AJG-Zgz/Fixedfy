using System.Xml.Linq;

namespace Fixedfy.Api.Tests.Resources;

/// <summary>
/// Puerta de traducción de los mensajes de autenticación (spec 002, tarea 3.3; AGENTS.md §8): el
/// neutral inglés (<c>AuthTexts.resx</c>) y su <c>es-ES</c> deben tener EXACTAMENTE las mismas
/// claves, con valores no vacíos y sin información técnica ni PII.
/// </summary>
public sealed class AuthTextsResourceParityTests
{
    private static readonly string[] ExpectedKeys =
    [
        "InvalidCredentials",
        "AccountLocked",
        "RefreshExpired",
        "TokenReused",
        "MissingRefreshToken",
        "RateLimitExceeded",
        "NoActiveMembership",
        "ValidationError",
        "InvalidRefreshToken",
        "RateLimiterUnavailable",
        // Spec 003: códigos de tenancy (mapping TenancyProblemWriter + gate H6).
        "PasswordChangeRequired",
        "InvalidSlug",
        "SlugTaken",
        "WeakPassword",
        "EmailNotAvailable",
        "Forbidden",
        "SelfManagement",
        "LastActiveAdmin",
        "UserNotFound",
        "OrganizationNotFound",
        "InvalidTransition",
        "PasswordChangeNotRequired",
        "ProvisionRateLimited",
        "InvalidRole",
        "InvalidName",
        // Spec 004: códigos de 2FA (gate H-03 + TenancyProblemWriter + verify, T5).
        "TwoFactorRequired",
        "TwoFactorMandatory",
        "TwoFactorAlreadyEnabled",
        "TwoFactorNotPending",
        "TwoFactorNotEnabled",
        "TwoFactorTokenInvalid",
        "TwoFactorCodeInvalid",
        "TwoFactorLocked",
    ];

    private static readonly string[] ResourceFiles =
    [
        "AuthTexts.resx",
        "AuthTexts.es-ES.resx",
    ];

    [Fact]
    public void AuthTexts_SpanishAndNeutral_HaveTheExpectedSameKeys()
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
    public void AuthTexts_EveryCulture_HasNonEmptyValues()
    {
        foreach (var file in ResourceFiles)
        {
            foreach (var (key, value) in ReadResource(file))
            {
                Assert.False(
                    string.IsNullOrWhiteSpace(value),
                    $"El recurso «{key}» de «{file}» está vacío: se serviría un mensaje de auth sin texto.");
            }
        }
    }

    /// <summary>
    /// OWASP/ASVS: el texto de usuario no puede revelar tipo de excepción, pila, credenciales ni
    /// rutas internas. Se comprueba en la fuente, no solo en la respuesta.
    /// </summary>
    [Fact]
    public void AuthTexts_Values_AreUserFacingOnly()
    {
        foreach (var file in ResourceFiles)
        {
            foreach (var (key, value) in ReadResource(file))
            {
                Assert.DoesNotContain("Exception", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Stack", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("password", value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("/", value, StringComparison.Ordinal);
                Assert.DoesNotContain("\\", value, StringComparison.Ordinal);
                Assert.False(value.Contains('<'), $"{file}:{key} contiene marcado.");
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ReadResource(string fileName)
    {
        var path = Path.Combine(FindBackendRoot(), "src", "Fixedfy.Api", "Resources", fileName);
        Assert.True(File.Exists(path), $"Falta el recurso de auth localizado: {path}");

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
