using System.Net;
using System.Text.Json;
using Fixedfy.Api.Tenancy;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Ports;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Tenancy;

/// <summary>
/// Tarea 3.5 — delta <c>multi-tenant-foundation</c>, "Origen confiable del contexto de tenant"
/// (AGENTS.md §3 y §15). El tenant se deriva SIEMPRE del claim <c>tenant_id</c> del token y la
/// cabecera <c>X-Tenant-Slug</c> se valida contra el claim <c>tenant_slug</c>: NUNCA manda un
/// identificador enviado en el cuerpo o en parámetros.
/// </summary>
/// <remarks>
/// No hay endpoints de negocio ni BD en esta fase (decisión P1), así que la "operación que requiere
/// tenant" se ejercita contra el endpoint mínimo del seam <c>/__test-only/tenant-required</c>
/// (inactivo en Production y sin bandera <c>Testing:FaultEndpoint</c>). La autenticación se simula
/// con el esquema de prueba del factory (<see cref="TestAuthenticationMiddleware"/>), producto
/// agnóstico: la spec 002 pondrá el JWT real sobre el mismo <c>HttpContext.User</c>.
/// </remarks>
public sealed class TenantContextIntegrationTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private const string TenantRequiredPath = "/__test-only/tenant-required";
    private const string TenantSlugHeader = "X-Tenant-Slug";

    [Fact]
    public async Task TenantClaim_Valido_OperationAllowed()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // El claim resuelto ES la autoridad: el endpoint devolv el tenant del token, no null.
        Assert.Equal(TenantA, document.RootElement.GetProperty("tenant-id").GetGuid());
    }

    [Fact]
    public async Task TenantHeader_MismatchWithToken_Returns403()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        // El token declara el slug "tenant-a"; la cabecera pide "tenant-b" ⇒ inconsistencia ⇒ 403.
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantSlug, "tenant-a");
        client.DefaultRequestHeaders.Add(TenantSlugHeader, "tenant-b");

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(403, document.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task TenantHeader_MatchesToken_OperationAllowed()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantSlug, "tenant-a");
        client.DefaultRequestHeaders.Add(TenantSlugHeader, "tenant-a");

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Token_WithoutTenantClaim_OperationDenied()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        // Token válido (usuario autenticado) PERO sin claim tenant_id: la operación que lo
        // requiere se rechaza, jamás se ejecuta sin contexto resuelto (delta, escenario 2).
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.User, "usuario-sin-tenant");

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(403, document.RootElement.GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData("no-es-un-guid")]
    [InlineData("")]
    public async Task TenantClaim_InvalidGuid_OperationDenied(string rawClaim)
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        // Claim presente pero inválido ⇒ se trata como "sin contexto" (fallo seguro, nunca todas).
        if (rawClaim.Length > 0)
        {
            client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, rawClaim);
        }

        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.User, "u");

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TenantHeader_OnAnonymousRequest_WithoutToken_Returns403()
    {
        // Host SIN esquema de autenticación de pruebas: el producto real (spec 001) aún no emite
        // JWT; una cabecera X-Tenant-Slug sin token que la respalde es una afirmación huérfana.
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);
        var client = factory.CreateClient();

        client.DefaultRequestHeaders.Add(TenantSlugHeader, "cualquiera");

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task TenantQueryParameter_IsNotAuthority_IgnoresClientSuppliedId()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        // Un Guid de tenant en la query (OTRO) NO desplaza al del token: la autoridad es el claim.
        var tenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));

        var response = await client.GetAsync($"{TenantRequiredPath}?tenant-id={tenantB:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(TenantA, document.RootElement.GetProperty("tenant-id").GetGuid());
    }

    /// <summary>
    /// Composición DI (exigencia del encargo): en el host real de la API, <see cref="ITenantContext"/>
    /// resuelve la implementación derivada del JWT, NO la <c>NullTenantContext</c> de defecto. La
    /// resolución no-nula con claim válido queda probada arriba por <see cref="TenantClaim_Valido_OperationAllowed"/>.
    /// </summary>
    [Fact]
    public void TenantContext_ApiHost_ResolvesJwtDerivedImplementation()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();

        var tenantContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        Assert.IsType<JwtTenantContext>(tenantContext);

        // Sin petición HTTP (fuera de RequestServices del host) no hay usuario ⇒ defecto nulo seguro.
        // La convención EF traduce null a "no coincide con ninguna fila", nunca a "todas".
        Assert.Null(tenantContext.TenantId);
    }

    // ---- Remediación BE-09 (auditoría 10.2): matriz de variantes del guard X-Tenant-Slug ----

    /// <summary>
    /// Contrato fijado: la comparación claim-vs-cabecera es case-insensitive (el slug es el propio
    /// claim del token; ignorar mayúsculas no amplía acceso — la identidad ya viene del token).
    /// </summary>
    [Theory]
    [InlineData("TENANT-A")]
    [InlineData("Tenant-A")]
    [InlineData("tEnAnT-a")]
    public async Task TenantHeader_CaseDifference_OperationAllowed(string headerCasing)
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantSlug, "tenant-a");
        client.DefaultRequestHeaders.Add(TenantSlugHeader, headerCasing);

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Contrato fijado: múltiple valor NO coincide nunca con el claim único ⇒ 403 (la concatenación
    /// "a, b" jamas es un slug; no se intenta elegir uno — AGENTS §15: la entrada ambigua no manda).
    /// </summary>
    [Fact]
    public async Task TenantHeader_MultipleValues_Returns403()
    {
        using var factory = CreateFactory();
        var request = new HttpRequestMessage(HttpMethod.Get, TenantRequiredPath);
        request.Headers.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        request.Headers.Add(TestAuthenticationHeaders.TenantSlug, "tenant-a");
        request.Headers.Add(TenantSlugHeader, "tenant-a");
        request.Headers.Add(TenantSlugHeader, "tenant-b");

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// Contrato fijado: OWS (espacios/tabulaciones) alrededor del valor se trima ANTES de comparar
    /// (el parser HTTP ya recorta; el guard trima también el claim: doble defensa, documentada).
    /// </summary>
    [Fact]
    public async Task TenantHeader_WhitespacePaddedValue_OperationAllowed()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantSlug, "tenant-a");
        client.DefaultRequestHeaders.TryAddWithoutValidation(TenantSlugHeader, "  tenant-a  ");

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Contrato fijado (maintain): token válido SIN claim tenant_slug + cabecera ⇒ 403.</summary>
    [Fact]
    public async Task TenantHeader_TokenWithoutSlugClaim_Returns403()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.User, "usuario-sin-slug");
        client.DefaultRequestHeaders.Add(TestAuthenticationHeaders.TenantId, TenantA.ToString("D"));
        client.DefaultRequestHeaders.Add(TenantSlugHeader, "cualquiera");

        var response = await client.GetAsync(TenantRequiredPath);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static FixedfyApiFactory CreateFactory()
        => new(enableTestFaultEndpoint: true, enableTestAuthentication: true);
}

/// <summary>
/// Regla pura de <see cref="JwtTenantContext"/> (unidad, sin host): el TenantId sale del claim
/// <c>tenant_id</c> de un usuario AUTENTICADO y es null si no hay token, no hay claim o el valor
/// no es un Guid. Cubre los caminos que el integration test no puede forzar por HTTP.
/// </summary>
public sealed class JwtTenantContextTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void TenantId_AuthenticatedClaim_ParsesGuid()
    {
        var context = CreateContext(authenticated: true, tenantIdClaim: TenantA.ToString("D"));

        Assert.Equal(TenantA, CreateTenantContext(context).TenantId);
    }

    [Fact]
    public void TenantId_NoToken_ReturnsNull()
    {
        var context = CreateContext(authenticated: false, tenantIdClaim: TenantA.ToString("D"));

        // Autorización: un claim sin identidad autenticada NO es autoridad (AGENTS §15).
        Assert.Null(CreateTenantContext(context).TenantId);
    }

    [Fact]
    public void TenantId_MissingClaim_ReturnsNull()
    {
        var context = CreateContext(authenticated: true, tenantIdClaim: null);

        Assert.Null(CreateTenantContext(context).TenantId);
    }

    [Fact]
    public void TenantId_NoHttpContextAtAll_ReturnsNull()
    {
        // Design-time / arranque: sin petición no hay usuario ⇒ sin contexto (fallo seguro).
        Assert.Null(CreateTenantContext(context: null).TenantId);
    }

    [Theory]
    [InlineData("no-es-un-guid")]
    [InlineData("11111111-1111-1111-1111-11111111111")]
    public void TenantId_MalformedClaim_ReturnsNull(string rawClaim)
    {
        var context = CreateContext(authenticated: true, tenantIdClaim: rawClaim);

        Assert.Null(CreateTenantContext(context).TenantId);
    }

    private static JwtTenantContext CreateTenantContext(HttpContext? context)
        => new(new HttpContextAccessor { HttpContext = context });

    private static HttpContext CreateContext(bool authenticated, string? tenantIdClaim)
    {
        var context = new DefaultHttpContext();

        if (authenticated)
        {
            var identity = new System.Security.Claims.ClaimsIdentity(authenticationType: "Test");
            if (tenantIdClaim is not null)
            {
                identity.AddClaim(new System.Security.Claims.Claim(JwtTenantContext.TenantIdClaim, tenantIdClaim));
            }

            context.User = new System.Security.Claims.ClaimsPrincipal(identity);
        }

        return context;
    }
}
