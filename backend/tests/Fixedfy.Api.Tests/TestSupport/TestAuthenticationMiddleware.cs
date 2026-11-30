using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Cabeceras del esquema de autenticación de pruebas (tarea 3.5). Son literals del contrato de
/// prueba, NO símbolos del producto: si el producto renombrara sus claims, estos tests deben
/// romper (mismo criterio que <see cref="TestFaultPaths"/>).
/// </summary>
public static class TestAuthenticationHeaders
{
    /// <summary>Presencia = sujeto autenticado (equivalente a un JWT verificado con éxito).</summary>
    public const string User = "X-Test-User";

    /// <summary>
    /// Valor del claim <c>tenant_id</c> del token. Se monta tal cual (incluso si no es un Guid)
    /// para poder probar la negativa «claim inválido ⇒ sin contexto resuelto».
    /// </summary>
    public const string TenantId = "X-Test-Tenant-Id";

    /// <summary>Valor del claim <c>tenant_slug</c> del token, contra el que se valida <c>X-Tenant-Slug</c>.</summary>
    public const string TenantSlug = "X-Test-Tenant-Slug";
}

/// <summary>
/// Esquema de autenticación de pruebas, equivalente funcional al <c>AddTestAuth</c> clásico (handler
/// que monta un <see cref="ClaimsPrincipal"/> desde cabeceras de prueba) adaptado a este producto:
/// spec 001 no tiene <c>UseAuthentication</c> real (eso es spec 002), así que el principal se fija
/// directamente sobre <see cref="HttpContext.User"/> — que es exactamente donde spec 002 pondrá el
/// resultado de validar el JWT. El producto permanece agnóstico: solo lee claims.
/// </summary>
/// <remarks>
/// <para>
/// Se implementa como <see cref="IStartupFilter"/> registrado vía <c>ConfigureTestServices</c>, NO
/// como <c>builder.Configure(...)</c>: verificado empíricamente (tarea 3.5) que inyectar middleware
/// con <c>Configure</c> desde el factory en una app de hosting mínimo (<c>WebApplication</c>)
/// reemplaza la tubería y desmapea los endpoints del producto (todo → 404). El filtro envuelve la
/// tubería real sin sustituirla: monta el usuario y delega en ella, preservando excepciones,
/// ProblemDetails y el seam existentes.
/// </para>
/// <para>
/// Sin cabeceras de prueba la petición permanece anónima: cero impacto en los tests existentes. El
/// principal se marca autenticado (<c>authenticationType</c> no nulo) porque el producto exige
/// identidad autenticada como autoridad: un claim sin autenticación NO cuenta (AGENTS.md §15).
/// </para>
/// </remarks>
public sealed class TestAuthenticationStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        ArgumentNullException.ThrowIfNull(next);

        return app =>
        {
            app.Use(async (context, requestNext) =>
            {
                var headers = context.Request.Headers;

                var hasUser = !StringValues.IsNullOrEmpty(headers[TestAuthenticationHeaders.User]);
                var hasTenant = !StringValues.IsNullOrEmpty(headers[TestAuthenticationHeaders.TenantId]);

                if (hasUser || hasTenant)
                {
                    var identity = new ClaimsIdentity(authenticationType: "Fixedfy.Tests");

                    // Los valores se copian LITERALES desde las cabeceras de prueba: «no-es-un-guid»
                    // llega como claim presente pero inválido y el producto debe tratarlo como
                    // sin-contexto (nunca intentar "arreglar" la entrada del cliente).
                    AddLiteralClaim(identity, headers, TestAuthenticationHeaders.User, ClaimTypes.NameIdentifier);

                    // El CorrelationEnricher lee userId desde claims JWT cortos (sub/nameid), no desde
                    // el URI largo de ClaimTypes.NameIdentifier. Spec 002 poblará sub/nameid con el JWT
                    // real; aquí se replica ese formato para ejercitar el enriquecido 5.2 end-to-end.
                    AddLiteralClaim(identity, headers, TestAuthenticationHeaders.User, "nameid");
                    AddLiteralClaim(identity, headers, TestAuthenticationHeaders.User, "sub");

                    AddLiteralClaim(identity, headers, TestAuthenticationHeaders.TenantId, "tenant_id");
                    AddLiteralClaim(identity, headers, TestAuthenticationHeaders.TenantSlug, "tenant_slug");

                    context.User = new ClaimsPrincipal(identity);
                }

                await requestNext();
            });

            // Después se invoca la tubería REAL del producto (guard + endpoints + ProblemDetails),
            // preservando todo lo que el producto ya registró. Aquí es donde el builder.Configure
            // del factory habría sustituido la tubería (404 generalizado); el filtro la envuelve.
            next(app);
        };
    }

    private static void AddLiteralClaim(ClaimsIdentity identity, IHeaderDictionary headers, string headerName, string claimType)
    {
        if (headers.TryGetValue(headerName, out var value) && !StringValues.IsNullOrEmpty(value))
        {
            identity.AddClaim(new Claim(claimType, value.ToString().Trim()));
        }
    }
}
