using System.Net.Http;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>Aserciones compartidas sobre respuestas HTTP del host de pruebas.</summary>
internal static class HttpAssertionExtensions
{
    /// <summary>Devuelve el único valor de una cabecera de respuesta.</summary>
    internal static string SingleHeaderValue(this HttpResponseMessage response, string headerName)
    {
        Assert.True(
            response.Headers.TryGetValues(headerName, out var values),
            $"Falta la cabecera de respuesta '{headerName}'.");

        return Assert.Single(values!);
    }
}
