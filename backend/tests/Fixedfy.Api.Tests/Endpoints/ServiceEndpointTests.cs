using System.Net;
using System.Text.Json;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Endpoints;

/// <summary>
/// Spec delta <c>api-foundation</c> — "Endpoint informativo de servicio" y convención JSON
/// kebab-case (tareas 2.2 y 2.5).
/// </summary>
public sealed class ServiceEndpointTests
{
    [Fact]
    public async Task RootEndpoint_Get_ReturnsServiceInfo()
    {
        using var factory = new FixedfyApiFactory();

        var response = await factory.CreateClient().GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Equal(ServiceEndpoints.ServiceName, root.GetProperty("service-name").GetString());
        Assert.Equal("v1", root.GetProperty("api-version").GetString());
        Assert.Equal("/swagger", root.GetProperty("docs-url").GetString());
        Assert.Equal("/health/ready", root.GetProperty("health-url").GetString());
    }

    [Fact]
    public async Task KebabCase_ServiceInfo_KeysAreKebabCase()
    {
        using var factory = new FixedfyApiFactory();

        var payload = await factory.CreateClient().GetStringAsync("/");
        using var document = JsonDocument.Parse(payload);

        var names = document.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        Assert.NotEmpty(names);

        // Convención global: ni PascalCase (nombre del miembro C#) ni camelCase.
        Assert.All(names, name => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", name));
        Assert.Contains("service-name", names);
        Assert.DoesNotContain("ServiceName", names);
        Assert.DoesNotContain("serviceName", names);
        Assert.DoesNotContain("DocsUrl", names);
        Assert.DoesNotContain("docsUrl", names);
    }
}
