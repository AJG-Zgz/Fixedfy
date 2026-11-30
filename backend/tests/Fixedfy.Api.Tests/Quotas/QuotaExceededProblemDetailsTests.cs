using System.Net;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Xunit;

namespace Fixedfy.Api.Tests.Quotas;

/// <summary>
/// Tarea 4.1 (rojo, forma verde en 4.2) — delta <c>quota-guard</c>, escenario «Cuota superada en
/// mock»: con <c>Billing:Enabled=true, Billing:Provider=Mock</c> y <c>MaxTicketsPerMonth</c>
/// agotado, la operación se deniega con <c>403</c> y ProblemDetails
/// <c>{ "code": "QuotaExceeded" }</c> (AGENTS.md §6).
/// </summary>
/// <remarks>
/// La operación que consume el guard es el probe del seam <c>/__test-only/quota-create-ticket</c>
/// (gated, nunca en Production): en P1 no hay endpoints de negocio. Deriva el tenant del claim del
/// token (T3.5) — el cliente no manda ningún id de tenant — y aplica el guard con la firma exacta
/// del delta. Los títulos localizados del 403 salen del mecanismo de T2.7.
/// </remarks>
public sealed class QuotaExceededProblemDetailsTests
{
    private const string QuotaProbePath = "/__test-only/quota-create-ticket";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task QuotaExceeded_MockLimitReached_Returns403ProblemDetailsWithCode()
    {
        using var factory = CreateFactory(("Billing:Mock:MaxTicketsPerMonth", "0"));

        var response = await CreateAuthenticatedClient(factory).GetAsync(QuotaProbePath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Equal(403, root.GetProperty("status").GetInt32());
        Assert.Equal("QuotaExceeded", root.GetProperty("code").GetString());

        // Sin filtrar el detalle técnico ni guías de ruta; título genérico (resx, defecto ES).
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));
        Assert.DoesNotContain("MockBillingProvider", body, StringComparison.Ordinal);
        Assert.DoesNotContain("at Fixedfy", body, StringComparison.Ordinal);

        // Correlación del contrato de errores (tarea 2.4) también en el 403 de cuota.
        Assert.True(root.TryGetProperty("trace-id", out _), "El ProblemDetails de cuota debe llevar trace-id.");
    }

    [Fact]
    public async Task QuotaExceeded_AcceptLanguageEnglish_KeepsLocalizedProblemTitle()
    {
        using var factory = CreateFactory(("Billing:Mock:MaxTicketsPerMonth", "0"));

        var client = CreateAuthenticatedClient(factory);
        client.DefaultRequestHeaders.Add("Accept-Language", "en");

        var response = await client.GetAsync(QuotaProbePath);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Access denied", document.RootElement.GetProperty("title").GetString());
        Assert.Equal("QuotaExceeded", document.RootElement.GetProperty("code").GetString());
    }

    /// <summary>Modo defecto (Billing desactivado): el mismo probe se responde con 200 (NoOp).</summary>
    [Fact]
    public async Task QuotaProbe_BillingDisabled_AllowsOperation()
    {
        using var factory = CreateFactory();

        var response = await CreateAuthenticatedClient(factory).GetAsync(QuotaProbePath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.GetProperty("allowed").GetBoolean());
    }

    private static FixedfyApiFactory CreateFactory(params (string Key, string Value)[] billingSettings)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Billing:Enabled"] = "true",
            ["Billing:Provider"] = "Mock",
            ["Billing:Mock:MaxAttachmentBytes"] = "1024",
        };

        foreach (var (key, value) in billingSettings)
        {
            settings[key] = value;
        }

        return new FixedfyApiFactory(settings, enableTestFaultEndpoint: true, enableTestAuthentication: true);
    }

    private static HttpClient CreateAuthenticatedClient(FixedfyApiFactory factory)
    {
        var client = factory.CreateClient();

        // El tenant del token es la autoridad (T3.5); la petición no envía ids de tenant propios.
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        return client;
    }
}
