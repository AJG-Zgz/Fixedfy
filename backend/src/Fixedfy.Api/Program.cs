using Fixedfy.Api;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Middleware;
using Fixedfy.Api.Tenancy;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure;
using Fixedfy.Infrastructure.Environments;
using MediatR;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

// Composición de capas: Api solo cablea; la lógica vive en Application/Infrastructure (AGENTS §2).
// AddFixedfyInfrastructure compone también el reloj UTC (IDateTimeProvider, tarea 3.2): ningún
// endpoint lo consume aún, pero queda resuelto desde DI para los casos de uso de 3.x/specs.
builder.AddFixedfySerilog();
builder.Services.AddFixedfyJson();
builder.Services.AddFixedfyLocalization();
builder.Services.AddFixedfyProblemDetails();
builder.Services.AddFixedfyOpenApi();

// 3.5: el ITenantContext derivado del JWT se compone ANTES que la infraestructura. Su
// TryAddScoped(NullTenantContext) respeta este registro previo ("host registra primero ⇒ gana",
// decisión del orquestador); así los casos de uso y la convención EF ven el claim tenant_id.
builder.Services.AddFixedfyTenancy();

// 3.5 (decisión explícita del orquestador): builder.Environment.EnvironmentName es la fuente
// autoritativa del gate Sqlite-Production (delta data-platform); config/env vars son fallback.
builder.Services.AddFixedfyInfrastructure(builder.Configuration, builder.Environment.EnvironmentName);
builder.Services.AddFixedfyHealthChecks();

// 4.5: seed SOLO Development/Test (gate sobre el entorno autoritativo; AGENTS §8). En
// Production/Staging no queda ni el IHostedService (observación: DevSeedHostCompositionTests).
builder.Services.AddFixedfyDevSeed(builder.Environment.EnvironmentName);

// Spec 008 (D3/D8, capado del transporte): el buffer de cada sección multipart se limita al
// tope del FICHERO (10 MB, Attachment.MaxSizeBytes); una sección que lo exceda lanza
// InvalidDataException y el endpoint de subida responde 413 (mismo código Attachment.TooLarge).
// El margen de overhead del transporte lo aplica el endpoint por Content-Length, no aquí.
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit =
    Fixedfy.Domain.Ticketing.Attachment.MaxSizeBytes);

// Spec 017 (BE-DO-01): rate limit de la subida de adjuntos por actor (partición sobre el sub
// del token), con el patrón 003/004 (RateLimitGate + IRateLimiter/MemoryRateLimiter) y valores
// por defecto en AttachmentRateLimitOptions (10/min/actor). Configurable por sección.
builder.Services.Configure<AttachmentRateLimitOptions>(
    builder.Configuration.GetSection(AttachmentRateLimitOptions.SectionName));

// 4.4: pipeline CQRS global (MediatR + ValidationBehavior + AddValidatorsFromAssembly) registrado
// en el composition root: Application define contratos; solo Api conoce los ensamblados cableados.
builder.Services.AddFixedfyMessaging();

// Spec 004 (S-02): adaptador Api del puerto IIpContext (replego de IP/UA para la auditoría de
// Application, que no toca HttpContext). AddHttpContextAccessor habilita el acceso por petición.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<Fixedfy.Application.Identity.Ports.IIpContext, Fixedfy.Api.Tenancy.HttpContextIpContext>();

// 9.4: CORS por allowlist desde configuración (ASVS V-5.3; AGENTS §3). Sin orígenes = sin política
// registrada: cero ACA, cross-origin denegado (defecto seguro; el producto no inventa orígenes).
builder.Services.AddFixedfyCors(builder.Configuration);

// 3.2 (spec 002): autenticación JWT Bearer RS256. Usa el entorno autoritativo del host para decidir
// PEM (Production) vs clave generada en archivo (Development/Test) y comparte la carga de clave con
// JwtTokenGenerator (sin duplicar generación). Debe registrarse antes de Build().
builder.Services.AddFixedfyAuthentication(builder.Environment.EnvironmentName);

// Spec 003 (C-01/H6/D5): autorización por permisos resueltos por BD por petición, con
// NEGACIÓN POR DEFECTO estructural (fallback policy del host) y gate del primer cambio de
// contraseña con exención por metadata. Debe registrarse antes de Build().
builder.Services.AddFixedfyAuthorization();

// Spec 004 (H-02, recomendación de BE-03): fail-fast de la clave maestra de protección de
// secretos (Identity:TwoFactor:EncryptionKey) EN EL ARRANQUE del host — sin ella el host no
// levanta (Production exige env/KeyVault; Development aporta la clave SOLO-DEV de
// appsettings.Development.json). El validador (TwoFactorKeyOptionsValidator, Infrastructure) es
// la autoridad del formato: base64 de exactamente 32 bytes.
builder.Services
    .AddOptions<Fixedfy.Infrastructure.Identity.Cryptography.TwoFactorKeyOptions>()
    .ValidateOnStart();

// Spec 004 (US-8/H-10): job de retención de usuarios desactivados, registrado SIEMPRE (el NoOp
// por configuración lo decide el runner en cada tick, H-14).
builder.Services.AddFixedfyRetentionJob();

// Spec 009 (T3): job de entrega de notificaciones por EMAIL (bucle PeriodicTimer ~30s sobre el
// runner singleton de Infrastructure), registrado SIEMPRE (fail-closed: sin SMTP configurado el
// tick es Skipped — la cola NO se consume y el host no se tumba).
builder.Services.AddFixedfyEmailDeliveryJob();

var app = builder.Build();

// 8.4 (CO-009, triage identity-auth): FUERA de sandbox la clave RSA de firma/validación se
// resuelve EN EL ARRANQUE (fail-fast): sin Jwt:SigningKeyPem el host no levanta. En
// Development/Test no se fuerza: la clave se genera en archivo en el primer uso (tarea 3.2).
AuthenticationSetup.WarmUpSigningKeys(app.Services, app.Environment.EnvironmentName);

// 1) Correlación: primero, para que X-Trace-Id esté también en las respuestas de error.
app.UseTraceCorrelation();

// 2) Registro de petición: envuelve todo el pipeline interior y mide su duración real.
app.UseFixedfyRequestLogging();

// 3) Localización (spec 001 §7): ES y EN por Accept-Language, defecto es-ES. ANTES del pipeline de
//    errores, para que el feature de cultura esté resuelto cuando se arma el ProblemDetails.
app.UseFixedfyRequestLocalization();

// 4) Errores RFC 7807 (spec 001 §4). .NET 8 no tiene app.UseProblemDetails(): la combinación
//    UseExceptionHandler + UseStatusCodePages sobre AddProblemDetails() es el equivalente exacto
//    (verificado: 400/401/403/404/409/422 y 500 → application/problem+json, sin detalle interno).
//    Los títulos/descripciones de esos códigos salen ya localizados de los .resx (tarea 2.7).
app.UseExceptionHandler();
app.UseStatusCodePages();

// 9.4 + BE-05 (auditoría 10.2): reescritura X-Forwarded-* SOLO con lista de confianza explícita
// (Security:Forwarded:KnownProxies/KnownNetworks). Flag ON sin lista = no se aplica + warning
// (fail-closed; antes cualquier cliente forjaba el scheme). Leer aquí (post-Build) permite ver las
// fuentes que añade WebApplicationFactory. ANTES de UseSecurityHeaders para que el gate HSTS vea
// el scheme reescrito. Con TLS directo de Kestrel (deploy 8443) no intervienen cabeceras.
app.UseFixedfyForwardedHeaders();

// 9.4: cabeceras de seguridad (nosniff/XFO/Referrer/Permissions/CORP/X-PCDP/COOP/CSP bifurcada;
//    HSTS solo Production+HTTPS) + CORS por allowlist. El callback OnStarting se inscribe aquí,
//    antes de cualquier reescritura del cuerpo (StatusCodePages/ProblemDetails re-registran el
//    suyo sobre el MISMO feature): la lista de callbacks vive en HttpProtocol, no en la respuesta,
//    así que ni el cortocircuito 403 del guard ni el writer de errores borran estas cabeceras
//    (verificado por tests en /, health, 404, 400, 403, 500, swagger.json y UI).
app.UseSecurityHeaders();
app.UseFixedfyCors();

// 3.2 (spec 002): autenticación ANTES del guard de tenant (que lee los claims del token) y
// autorización antes de los endpoints protegidos. Sin token válido la petición sigue anónima y cada
// endpoint decide con RequireAuthorization.
app.UseAuthentication();

// 3.5: guard X-Tenant-Slug vs claim tenant_slug del token (403 ante inconsistencia). Después del
//    pipeline de errores para que ese 403 salga como ProblemDetails localizado; antes de endpoints.
app.UseTenantHeaderConsistency();

app.UseAuthorization();

// 5) Documentación SOLO en Development: en Production /swagger y su documento no se mapean → 404.
if (app.Environment.IsDevelopment())
{
    app.UseFixedfyOpenApi();
}

// Sin UseHttpsRedirection en esta fase: los probes de salud no deben recibir 307 y el TLS dev se
// resuelve en deploy/ (compose, tarea 6.1). Las cabeceras de seguridad de la API llegaron con 9.4
// (UseSecurityHeaders); el redirect HTTPS/hosts de cabecera siguen siendo terreno de deploy.

app.MapServiceInfoEndpoint();
app.MapFixedfyHealthEndpoints();

// 3.1 (spec 002): superficie de autenticación sobre /api/v1/auth.
app.MapAuthEndpoints();

// Spec 003: tenancy self-service (US-1) y gestión de usuarios por el Admin (US-5/US-6).
app.MapOrganizationEndpoints();
app.MapUserEndpoints();

// Spec 004: 2FA del propio usuario (US-1/US-4/US-5) y privacidad RGPD ya mapeada en me/*.
app.MapTwoFactorEndpoints();

// Spec 005: taxonomía de Ticketing — categorías y prioridades (US-1…US-4).
app.MapCategoryEndpoints();
app.MapPriorityEndpoints();

// Spec 006: incidencias de Ticketing — crear (US-1), lista (US-2) y detalle (US-3).
app.MapIncidentEndpoints();

// Spec 008: adjuntos de la incidencia — descarga por attachmentId con cabeceras seguras (D5).
app.MapAttachmentEndpoints();

// Spec 009: feed de notificaciones in-app — lista paginada, unread-count y marca de lectura
// idempotente (US-4/US-5, ownership = actor del JWT).
app.MapNotificationEndpoints();

// Seam EXCLUSIVO de pruebas: la allowlist ÚNICA de sandbox (BE-02, auditoría 10.2 — antes era
// denylist !IsProduction: Staging y nombres desconocidos lo exponían) Y bandera explícita
// Testing:FaultEndpoint=true. Vive en el pipeline (no inyectable desde WebApplicationFactory antes
// de UseExceptionHandler, verificado empíricamente); ExcludeFromDescription lo oculta del OpenAPI.
// Ver TestFaultPaths.cs en Api.Tests y spec 001 plan §4.
if (SandboxEnvironments.IsSandbox(app.Environment.EnvironmentName)
    && app.Configuration["Testing:FaultEndpoint"] is "true")
{
    var testOnly = app.MapGroup("/__test-only").ExcludeFromDescription();
    testOnly.MapGet("/unhandled", (HttpContext context) => throw new InvalidOperationException(
        "SENTINELA-NO-DEBE-APARECER-EN-LA-RESPUESTA: fallo interno simulado (posible ruta C:\\ruta\\local y Password=secreto)"))
        .AllowAnonymous(); // seam de fallo, no endpoint protegido (C-01: la omisión es defecto).
    testOnly.MapGet("/status/{statusCode:int}", (int statusCode) => Results.StatusCode(statusCode))
        .AllowAnonymous(); // seam de estado, no endpoint protegido.

    // Tarea 3.5: representación mínima de una "operación que requiere tenant" (delta
    // multi-tenant-foundation, escenario «Sin claim de tenant»): en 001 no hay endpoints de negocio
    // (P1), así que este probe ejerce el contrato real — lee ITenantContext (claim tenant_id del
    // token vía JwtTenantContext) y NUNCA se ejecuta sin contexto resuelto: null ⇒ 403 vacío que
    // UseStatusCodePages convierte en ProblemDetails localizado. El eco del Guid verifica además la
    // composición DI del host con identidad autenticada.
    // Spec 003 (C-01): AllowAnonymous EXPLÍCITO — el probe verifica COMPOSICIÓN de ITenantContext
    // (con la identidad sintética que monta el middleware de tests), no autorización de producto.
    testOnly.MapGet("/tenant-required", (ITenantContext tenant) => tenant.TenantId is { } tenantId
        ? Results.Ok(new { TenantId = tenantId })
        : Results.StatusCode(StatusCodes.Status403Forbidden))
        .AllowAnonymous();

    // Tarea 4.2: probe de la cuota de creación de ticket. Deriva el tenant SOLO del claim (T3.5,
    // nunca del cliente) y aplica IQuotaGuard; si la deniega, lanza QuotaExceededException que
    // ProblemDetailsSetup mapea a 403 { "code": "QuotaExceeded" }. Con Billing desactivado (defecto)
    // el NoOp permite ⇒ 200 { allowed: true }.
    testOnly.MapGet("/quota-create-ticket", (IQuotaGuard quota, ITenantContext tenant) =>
    {
        if (tenant.TenantId is not { } authenticatedTenant)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!quota.AllowCreateTicket(authenticatedTenant))
        {
            throw new QuotaExceededException(authenticatedTenant, "MaxTicketsPerMonth");
        }

        return Results.Ok(new { Allowed = true });
    })
    .AllowAnonymous(); // Spec 003 (C-01): probe de composición de IQuotaGuard, no endpoint protegido.

    // Tarea 4.4: probe del pipeline CQRS global. El comando se envía por ISender; el
    // ValidationBehavior propio corre ANTES del handler: forma inválida ⇒ 400 RFC7807
    // { code:"ValidationFailed", errors:{campo-kebab:[mensajes]} } sin ejecutar el handler;
    // válido ⇒ 200 con el eco del marcador. (Seam gated: el producto no expone endpoints
    // artificiales de validación — plan §4.)
    testOnly.MapPost("/validation", async (SeamValidationCommand command, ISender sender, CancellationToken cancellationToken) =>
        Results.Ok(new { Executed = true, Result = await sender.Send(command, cancellationToken) }))
        .AllowAnonymous(); // Spec 003 (C-01): probe del pipeline de validación, no endpoint protegido.

    // Spec 003, C-02 (H6): TESTIGO REAL de la negación por defecto. Un endpoint SIN política
    // explícita (ni RequireAuthorization ni AllowAnonymous) cae en la fallback policy del host
    // (DefaultDenyRequirement) y queda INACCESIBLE, fail-closed en ambas direcciones: AUTENTICADO
    // con token válido y membership activa ⇒ 403 Forbidden (Forbid del middleware de autorización,
    // escrito como ProblemDetails por TenancyAuthorizationResultHandler); ANÓNIMO ⇒ 401 challenge
    // (semántica estándar del middleware ante política denegada sin usuario autenticado; el
    // ProblemDetails localizado lo escribe StatusCodePages). Corrección documental IMP-02 (T6):
    // este comentario decía "anónimo ⇒ 403"; el contrato observable verificado por los tests
    // FallbackDeny_* de TenancyEndpointsTests y TenancyIsolationNegativeTests es 401/403 según el
    // usuario. La omisión de política es el defecto, no una puerta abierta. Gated por el mismo
    // seam de pruebas.
    testOnly.MapGet("/fallback-deny", (HttpContext context) => Results.Ok(new { Reached = true }));
}

app.Run();

/// <summary>
/// Expuesto para <c>WebApplicationFactory&lt;Program&gt;</c> en Fixedfy.Api.Tests.
/// No añade superficie a la aplicación.
/// </summary>
public partial class Program;
