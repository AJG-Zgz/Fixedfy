using System.Net;
using Fixedfy.Api.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Security;

/// <summary>
/// Tarea 9.4 — cabeceras de seguridad de la API (AGENTS §3 OWASP; baseline ASVS L2; matriz
/// design.md). Verificadas sobre rutas reales del producto: informativa, health, 404 (rutas
/// cortocircuitadas por el pipeline de códigos), 400 ProblemDetails, el seam autenticado
/// (403/200), el documento OpenAPI y la UI de Swagger en Development; y el gate de entorno para
/// HSTS (solo Production + HTTPS) y para /swagger (solo Development).
/// </summary>
/// <remarks>
/// Los valores esperados son LITERALES de contrato (mismo criterio que los tests de localización):
/// si el producto cambia una cabecera, esto rompe. La CSP se comprueba por sus directivas clave
/// (la cadena exacta de la rama Swagger puede evolucionar con Swashbuckle).
/// </remarks>
public sealed class SecurityHeadersTests
{
    private const string ContentTypeOptions = "X-Content-Type-Options";
    private const string FrameOptions = "X-Frame-Options";
    private const string ReferrerPolicy = "Referrer-Policy";
    private const string PermissionsPolicy = "Permissions-Policy";
    private const string Correlation = "Cross-Origin-Resource-Policy";
    private const string PermittedPolicies = "X-Permitted-Cross-Domain-Policies";
    private const string Csp = "Content-Security-Policy";
    private const string Coop = "Cross-Origin-Opener-Policy";
    private const string Hsts = "Strict-Transport-Security";
    private const string TraceHeader = "X-Trace-Id";

    private static readonly string[] AlwaysExpected =
    [
        ContentTypeOptions, FrameOptions, ReferrerPolicy, PermissionsPolicy,
        Correlation, PermittedPolicies, Csp,
    ];

    /// <summary>Todas las rutas clave (incluidas las cortocircuitadas por el pipeline de errores) llevan el set base.</summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/health/live")]
    [InlineData("/ruta-inexistente")]
    [InlineData("/__test-only/status/400")]
    public async Task SecurityHeaders_KeyRoutes_AllCarryBaseSet(string path)
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);
        var response = await factory.CreateClient().GetAsync(path);

        foreach (var header in AlwaysExpected)
        {
            Assert.True(
                response.Headers.TryGetValues(header, out _),
                $"Falta {header} en {path} ({(int)response.StatusCode}).");
        }

        Assert.Equal("nosniff", response.Headers.GetValues(ContentTypeOptions).Single());
        Assert.Equal("DENY", response.Headers.GetValues(FrameOptions).Single());
        Assert.Equal("no-referrer", response.Headers.GetValues(ReferrerPolicy).Single());
        Assert.Equal("same-origin", response.Headers.GetValues(Correlation).Single());
        Assert.Equal("none", response.Headers.GetValues(PermittedPolicies).Single());
    }

    /// <summary>El 400 ProblemDetails (pipeline de errores, sin endpoint) conserva el set base.</summary>
    [Fact]
    public async Task SecurityHeaders_ProblemDetailsRoute_CarriesBaseSet()
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);

        // 400 real vía validación CQRS del seam (4.4): comando inválido ⇒ ProblemDetails 400.
        var content = new StringContent("""{"email":"","display-name":""}""", System.Text.Encoding.UTF8, "application/json");
        var response = await factory.CreateClient().PostAsync("/__test-only/validation", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        foreach (var header in AlwaysExpected)
        {
            Assert.True(response.Headers.TryGetValues(header, out _), $"Falta {header} en el 400 ProblemDetails.");
        }
    }

    /// <summary>
    /// CSP de datos: estricta (default-src 'none') en JSON, health, documento OpenAPI y
    /// ProblemDetails — nunca debe exponerse la CSP relajada de la UI fuera de /swagger.
    /// </summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/health/live")]
    [InlineData("/swagger/v1/swagger.json")]
    public async Task Csp_DataRoutes_AreStrict(string path)
    {
        using var factory = new FixedfyApiFactory();
        var response = await factory.CreateClient().GetAsync(path);

        var csp = response.Headers.GetValues(Csp).Single();
        Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("base-uri 'none'", csp, StringComparison.Ordinal);
    }

    /// <summary>
    /// CSP de la UI Swagger (Development): relaja scripts/estilos (Swashbuckle inline+eval) pero
    /// mantiene bloqueados framing/base/form. Es la decisión documentada de 9.4: la alternativa
    /// (CSP estricta) rompería la consola; en Production /swagger no existe.
    /// </summary>
    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger")]
    public async Task Csp_SwaggerUi_DevelopmentAllowsSwashbuckle(string path)
    {
        using var factory = new FixedfyApiFactory();
        var response = await factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csp = response.Headers.GetValues(Csp).Single();
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("'unsafe-inline'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("default-src 'none'", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Coop_IsSameOrigin_OnDataRoutes()
    {
        using var factory = new FixedfyApiFactory();
        var response = await factory.CreateClient().GetAsync("/");

        Assert.Equal("same-origin", response.Headers.GetValues(Coop).Single());
    }

    /// <summary>
    /// HSTS (gate estricto): solo Production + HTTPS. Como TestServer solo habla HTTP, la rama
    /// HTTPS se ejercita con <c>X-Forwarded-Proto: https</c> +
    /// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c> (el middleware de headers reescritos de la
    /// plataforma, mismo mecanismo que usaría un proxy delante; en deploy/Dockerfile.api Kestrel
    /// sirve TLS directo en 8443 y IsHttps es cierto sin cabeceras).
    /// </summary>
    [Fact]
    public async Task Hsts_ProductionOverHttps_IsPresent()
    {
        using var factory = CreateForwardedFactory(FixedfyApiFactory.ProductionEnvironment);
        var response = await GetOverForwardedHttps(factory);

        Assert.Equal("max-age=31536000; includeSubDomains", response.Headers.GetValues(Hsts).Single());
    }

    [Theory]
    [InlineData(FixedfyApiFactory.DevelopmentEnvironment)]
    [InlineData("Staging")]
    public async Task Hsts_NonProductionEnvironments_AreAbsent(string environment)
    {
        using var factory = CreateForwardedFactory(environment);
        var response = await GetOverForwardedHttps(factory);

        Assert.False(response.Headers.Contains(Hsts));
    }

    [Fact]
    public async Task Hsts_ProductionOverPlainHttp_IsAbsent()
    {
        // Producción sin TLS (health local, proxy mal configurado): no se promete HSTS.
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.ProductionEnvironment);
        var response = await factory.CreateClient().GetAsync("/");

        Assert.False(response.Headers.Contains(Hsts));
    }

    /// <summary>
    /// CORS con allowlist sembrada (origen ficticio local): el origin permitido recibe ACA; un
    /// origin fuera de la lista, no. El producto no define orígenes por defecto (se prueban abajo).
    /// </summary>
    [Fact]
    public async Task Cors_AllowlistedOrigin_GetsAccessControlAllowOrigin()
    {
        const string allowed = "http://localhost:5173";
        const string foreign = "http://malicioso.example";

        using var factory = new FixedfyApiFactory(new Dictionary<string, string?>
        {
            // Clave indexada (sin ':' dentro del nombre): GetChildren() expone section.Value.
            ["Security:Cors:AllowedOrigins:0"] = allowed,
        });

        var ok = await GetWithOrigin(factory, allowed);
        Assert.Equal(allowed, SingleHeader(ok, "Access-Control-Allow-Origin"));

        var denied = await GetWithOrigin(factory, foreign);
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));
    }

    /// <summary>
    /// Regresión del gate de producción (cubre la decisión 2.6 y 9.4): en Production no hay
    /// /swagger → el documento 404, y AHÍ la CSP sí es estricta (no aplica la rama de la UI).
    /// </summary>
    [Fact]
    public async Task Swagger_ProductionEnvironment_NotFound_AndCspStaysStrict()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.ProductionEnvironment);
        var response = await factory.CreateClient().GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("default-src 'none'", response.Headers.GetValues(Csp).Single(), StringComparison.Ordinal);
    }

    /// <summary>Defecto seguro: sin configuración no hay CORS (cero ACA) ni siquiera con Origin presente.</summary>
    [Fact]
    public async Task Cors_NoConfiguredOrigins_SendsNoAccessControlHeaders()
    {
        using var factory = new FixedfyApiFactory();
        var response = await GetWithOrigin(factory, "http://cualquiera.example");

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    /// <summary>Anti-regresión: la correlación X-Trace-Id convive intacta con las cabeceras nuevas.</summary>
    [Fact]
    public async Task SecurityHeaders_DoNotRemoveTraceCorrelation()
    {
        using var factory = new FixedfyApiFactory();
        const string provided = "0af7651916cd43dd8448eb211c80319c";

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TraceHeader, provided);
        var response = await client.GetAsync("/");

        Assert.Equal(provided, SingleHeader(response, TraceHeader));
        foreach (var header in AlwaysExpected)
        {
            Assert.True(response.Headers.Contains(header), $"Falta {header} junto a la correlación.");
        }
    }

    /// <summary>
    /// BE-08 (remediación auditoría 10.2): antes el test añadía <c>X-Tenant-Slug</c> a la
    /// RESPUESTA (no-op) y asertaba un 200. Ahora ejercita el guard REAL: token con claim
    /// <c>tenant_slug=tenant-a</c> + cabecera de PETICIÓN <c>X-Tenant-Slug: tenant-b</c> ⇒ 403
    /// cortocircuitado ANTES del endpoint, con ProblemDetails intactos y el set base de cabeceras
    /// (el callback OnStarting sobrevive al cortocircuito).
    /// </summary>
    [Fact]
    public async Task SecurityHeaders_TenantMismatchDenial_KeepsProblemDetailsAndCarriesBaseSet()
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true, enableTestAuthentication: true);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, Guid.NewGuid().ToString("D"));
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantSlug, "tenant-a");
        client.DefaultRequestHeaders.Add("X-Tenant-Slug", "tenant-b");

        var response = await client.GetAsync("/__test-only/tenant-required");

        // Negación real del guard (T3.5).
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(403, document.RootElement.GetProperty("status").GetInt32());

        // Y el set base de seguridad presente en la respuesta negada.
        foreach (var header in AlwaysExpected)
        {
            Assert.True(
                response.Headers.TryGetValues(header, out _),
                $"Falta {header} en el 403 del guard de tenant.");
        }

        Assert.Equal("nosniff", response.Headers.GetValues(ContentTypeOptions).Single());
        Assert.Equal("DENY", response.Headers.GetValues(FrameOptions).Single());
    }

    /// <summary>
    /// Host con TLS "reescrito por proxy": flag ON + lista de confianza explícita (BE-05) — sin
    /// lista la reescritura NO se aplica (fail-closed), como fija Hsts_ForgedProtoWithoutTrustList.
    /// 127.0.0.1 es la RemoteIpAddress de TestServer (el "proxy inmediato" simulado).
    /// </summary>
    private static FixedfyApiFactory CreateForwardedFactory(string environment)
        => new(
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true",
                ["Security:Forwarded:KnownProxies:0"] = "127.0.0.1",
            },
            environment);

    /// <summary>
    /// BE-05 e2e: flag ON sin lista de confianza ⇒ la reescritura no se aplica; un cliente que
    /// forja <c>X-Forwarded-Proto: https</c> en Production NO activa el gate HSTS.
    /// </summary>
    [Fact]
    public async Task Hsts_ForgedProtoWithoutTrustList_IsNotApplied()
    {
        using var factory = new FixedfyApiFactory(
            new Dictionary<string, string?> { ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true" },
            FixedfyApiFactory.ProductionEnvironment);

        var response = await GetOverForwardedHttps(factory);

        Assert.False(response.Headers.Contains(Hsts));
    }

    private static async Task<HttpResponseMessage> GetOverForwardedHttps(FixedfyApiFactory factory)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("X-Forwarded-Proto", "https");
        return await factory.CreateClient().SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetWithOrigin(FixedfyApiFactory factory, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Origin", origin);
        return await factory.CreateClient().SendAsync(request);
    }

    private static string SingleHeader(HttpResponseMessage response, string name)
    {
        Assert.True(response.Headers.TryGetValues(name, out var values), $"Falta {name}.");
        return Assert.Single(values!);
    }
}
