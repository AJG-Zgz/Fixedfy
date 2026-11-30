using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using Fixedfy.Api.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Fixedfy.Api.Tests.Observability;

/// <summary>
/// Sink de memoria mínimo (<see cref="ILogEventSink"/> de Serilog core): CERO paquetes nuevos
/// (la alternativa Serilog.Sinks.InMemory no está declarada en plan §9). Captura mensaje,
/// propiedades y excepción de cada evento tal como los vería cualquier destino de producción.
/// </summary>
internal sealed class MemoryLogSink : ILogEventSink
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyCollection<string> Lines => _lines.ToArray();

    public void Emit(LogEvent logEvent)
    {
        var builder = new StringBuilder();
        builder.Append(logEvent.MessageTemplate.Render(logEvent.Properties));

        foreach (var property in logEvent.Properties)
        {
            builder.Append(" | ").Append(property.Key).Append('=').Append(property.Value);
        }

        if (logEvent.Exception is not null)
        {
            builder.Append(" | EX=").Append(logEvent.Exception);
        }

        _lines.Enqueue(builder.ToString());
    }
}

/// <summary>
/// Tarea 5.1 (rojo) — delta <c>observability</c>, "Prohibición de PII y secretos en logs"
/// (AGENTS §8/§10, plan §8): una petición cuyo query, cuerpo y cabecera Authorization llevan
/// centinelas no debe dejar NINGUNA de esas cadenas en el sink. Se ejercita contra la tubería
/// Serilog REAL del host (niveles levantados por configuración; enriquecedores y plantillas son
/// los del producto). El guard anti-verde-vacuo es el evento esperado del propio request.
/// </summary>
/// <remarks>
/// Tarea 5.2 — "Logs estructurados con correlación": los eventos del request autenticado incluyen
/// <c>traceId</c> (propagado del X-Trace-Id), <c>tenantId</c> (claim tenant_id, T3.5) y
/// <c>userId</c> (claims JWT cortos — NUNCA el email como userId).
/// </remarks>
public sealed class RequestLogPiiSinkTests
{
    private const string EmailMarker = "PII-EMAIL@dominio.test";
    private const string QueryNoteMarker = "PII-NOTA-CONSULTA";
    private const string TokenMarker = "PII-TOKEN-BEARER-0123456789";
    private const string BodyMarker = "PII-CUERPO-INCIDENCIA";
    private const string UserMarker = "usuario-prueba-42";
    private const string TraceMarker = "0af7651916cd43dd8448eb211c80319c";

    private static readonly Guid TenantMarker = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task SerilogSink_RequestWithPii_LogsWithoutPii()
    {
        var sink = new MemoryLogSink();
        using var factory = CreateFactory(sink);
        var client = CreateAuthenticatedClient(factory, withAuthorization: true);

        // 1) GET con PII en query (email + nota).
        await client.GetAsync($"/__test-only/tenant-required?email={Uri.EscapeDataString(EmailMarker)}&nota={QueryNoteMarker}");

        // 2) POST con contenido sensible en el cuerpo (seam de validación, 400 o 200: ni uno ni otro se registran).
        await client.PostAsync(
            "/__test-only/validation",
            new StringContent($$"""{"email":"{{BodyMarker}}@dominio.test","display-name":"{{BodyMarker}}"}""",
                Encoding.UTF8,
                "application/json"));

        // 3) Excepción no controlada durante petición autenticada (delta, escenario 2): la traza
        //    técnica del SERVER queda (centinela propio del seam), pero query y token, NO.
        await client.GetAsync($"/__test-only/unhandled?email={Uri.EscapeDataString(EmailMarker)}");

        // Anti-verde-vacuo: sin eventos capturados el test no diría nada.
        Assert.NotEmpty(sink.Lines);

        foreach (var marker in new[] { EmailMarker, QueryNoteMarker, TokenMarker, BodyMarker })
        {
            Assert.All(sink.Lines, line => Assert.DoesNotContain(marker, line, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task SerilogEvents_RequestWithPii_KeepTechnicalTraceOnly()
    {
        var sink = new MemoryLogSink();
        using var factory = CreateFactory(sink);
        var client = CreateAuthenticatedClient(factory, withAuthorization: true);

        await client.GetAsync($"/__test-only/unhandled?email={Uri.EscapeDataString(EmailMarker)}");

        // El evento del fallo existe (traza técnica permitida) y comparte el traceId del request.
        Assert.Contains(sink.Lines, line => line.Contains(TraceMarker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SerilogEvents_AuthenticatedRequest_CorrelatedTraceTenantAndUserId()
    {
        var sink = new MemoryLogSink();
        using var factory = CreateFactory(sink);
        var client = CreateAuthenticatedClient(factory, withAuthorization: false);

        // Centinela de cableado: evento emitido a través del ILoggerFactory del host.
        factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
            .CreateLogger("Fixedfy.Tests.Sentinel").LogInformation("SENTINELA-CAPTURA-77");

        // 400 deliberado: el evento de completado se escribe ANTES de devolver la respuesta y
        // queda enriquecido por el enriquecedor de correlación (fuente Serilog.AspNetCore,
        // no sujeta al override de Microsoft.AspNetCore).
        await client.PostAsync(
            "/__test-only/validation",
            new StringContent("""{"email":"","display-name":""}""", Encoding.UTF8, "application/json"));

        Assert.Contains(sink.Lines, line => line.Contains("SENTINELA-CAPTURA-77", StringComparison.Ordinal));

        // Delta "Petición trazable de extremo a extremo": misma traza para todas las entradas del
        // request, con tenantId (claim tenant_id) y userId (claim sub/nameid, NUNCA el email).
        Assert.Contains(sink.Lines, line =>
            line.Contains("traceId=", StringComparison.Ordinal)
            && line.Contains(TraceMarker, StringComparison.Ordinal));

        Assert.Contains(sink.Lines, line =>
            line.Contains($"tenantId=\"{TenantMarker:D}\"", StringComparison.OrdinalIgnoreCase)
            && line.Contains($"userId=\"{UserMarker}\"", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Remediación BE-01 (auditoría 10.2): un anónimo NO puede forjar la atribución de logs. El
    /// campo <c>tenantId</c> sale SOLO de claims de identidad autenticada (como JwtTenantContext);
    /// la cabecera <c>X-Tenant-Slug</c> deja de ser fallback del enriquecedor. Request anónimo con
    /// slug centinela ⇒ cero <c>tenantId</c> y cero centinela en cualquier evento del sink.
    /// </summary>
    [Fact]
    public async Task SerilogSink_AnonymousTenantSlugHeader_DoesNotForgeTenantId()
    {
        const string poisonSlug = "POISON-SLUG-BE01";

        var sink = new MemoryLogSink();
        using var factory = CreateFactory(sink);

        // Sin cabeceras X-Test-*: petición anónima (el test-auth solo monta principal si las ve).
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Slug", poisonSlug);

        await client.GetAsync("/");

        // Anti-verde-vacuo: el request generó eventos (el 403 del guard produce completado/errores).
        Assert.NotEmpty(sink.Lines);

        // Ningún evento lleva el slug del cliente como tenantId ni como valor de propiedades...
        Assert.All(sink.Lines, line =>
        {
            Assert.DoesNotContain(poisonSlug, line, StringComparison.Ordinal);
            Assert.DoesNotContain("tenantId=", line, StringComparison.Ordinal);
        });
    }

    private static FixedfyApiFactory CreateFactory(MemoryLogSink sink)
        => new(
            new Dictionary<string, string?>
            {
                // ÚNICAMENTE niveles (config); enriquecedores, plantillas y sinks son la tubería real.
                ["Serilog:MinimumLevel:Default"] = "Information",
                ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Warning",
                ["Serilog:MinimumLevel:Override:Serilog.AspNetCore.RequestLoggingMiddleware"] = "Information",
            },
            enableTestFaultEndpoint: true,
            enableTestAuthentication: true,
            configureTestServices: services => services.AddSingleton<ILogEventSink>(sink));

    private static HttpClient CreateAuthenticatedClient(FixedfyApiFactory factory, bool withAuthorization)
    {
        var client = factory.CreateClient();

        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.User, UserMarker);
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantMarker.ToString("D"));
        client.DefaultRequestHeaders.Add("X-Trace-Id", TraceMarker);

        if (withAuthorization)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenMarker);
        }

        return client;
    }
}
