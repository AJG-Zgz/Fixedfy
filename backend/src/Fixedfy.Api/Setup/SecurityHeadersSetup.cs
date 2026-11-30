namespace Fixedfy.Api.Setup;

/// <summary>
/// Cabeceras de seguridad de la API y CORS por allowlist (tarea 9.4; AGENTS §3 OWASP; baseline
/// ASVS L2; matriz design.md "Seguridad y trazabilidad OWASP"). La API sirve JSON/health/OpenAPI:
/// la política es "documentos bloqueados, framing prohibido, sniffer off, HSTS solo en producción".
/// </summary>
/// <remarks>
/// <para>
/// Decisiones documentadas de la tarea:
/// <list type="bullet">
/// <item><b>CSP bifurcada</b>: respuestas de DATOS (JSON, health, ProblemDetails, swagger.json,
/// 404) con <c>default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'</c>.
/// La UI de Swagger (solo Development: en Production no se mapea — decisión 2.6) recibe CSP propia
/// con <c>script-src/style-src 'unsafe-inline' 'unsafe-eval'</c> porque Swashbuckle 6.6.2 incrusta
/// script/estilo inline y su arranco estándar usa eval: la CSP estricta rompería la consola.
/// Ambs rutas cubiertas por tests. La CSP del bundle web estático es la decisión D6 de design.md
/// (deploy/) y NO se cierra aquí (área y límite P1 registrados en el informe).</item>
/// <item><b>X-Frame-Options: DENY</b> se emite además de <c>frame-ancestors 'none'</c>: el brief
/// ofrecía "XFO o CSP"; el prioriza CSP pero en una API JSON ambas conviven sin coste (defensa en
/// profundidad para clientes heredados).</item>
/// <item><b>Permissions-Policy</b>: deny explícito del set sensible (geolocation/cámara/mic/periféricos)
/// — la API no usa ninguna capacidad del navegador.</item>
/// <item><b>HSTS</b> solo con entorno Production Y request HTTPS (mismo doble gate que
/// <c>UseHsts()</c> de la plataforma; en Production sobre HTTP plano NO se promete). Valor
/// <c>max-age=31536000; includeSubDomains</c>, sin <c>preload</c> (decisión explícita: exige
/// registro público + HTTPS garantizado en todos los subdominios). En TestServer (HTTP) la rama
/// HTTPS se ejercita en tests con <c>X-Forwarded-Proto</c> +
/// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c>; en deploy (Dockerfile.api) Kestrel sirve TLS
/// directo en 8443 y el gate es real sin cabeceras.</item>
/// <item><b>COOP</b>: ASVS L2 no lo exige explícitamente; se emite <c>same-origin</c> (coste cero,
/// API JSON no abre ventanas OAuth cruzadas; documentado como valor-aadido). <b>CORP</b> y
/// <b>X-Permitted-Cross-Domain-Policies</b> sí aplican por la política de no-inspección/aislamiento.</item>
/// <item><b>CORS allowlist SIN ORÍGENES INVENTADOS</b>: el producto NO define orígenes; vienen de
/// <c>Security:Cors:AllowedOrigins</c> (env vars/config por entorno). Sin configuración, la
/// política default permite CERO orígenes: ninguna respuesta gana
/// <c>Access-Control-Allow-Origin</c> (los requests same-origin no la necesitan; un navegador
/// cross-origin queda bloqueado). Antes no existía CORS configurado en el repo (revisado: sin
/// <c>AddCors</c> ni <c>AllowAnyOrigin</c>): se añade el cableado, no se relaja nada.</item>
/// </list>
/// </para>
/// <para>
/// Implementación: un middleware mínimo que inscribe un callback <c>OnStarting</c> ANTES del
/// pipeline de errores. El feature <c>IHttpStartupFeature</c> mantiene la LISTA de callbacks y, al
/// hacer flush, los ejecuta todos en orden de inscripción: el nuestro (primero, fijación) y el del
/// <c>StatusCodePages/ProblemDetailsWriter</c> (después, escritura del cuerpo) conviven; ninguna
/// reescritura posterior borra las cabeceras y ninguna ruta (endpoints, cortocircuitos del guard de
/// tenant, 404/400/403/500) se salva. <c>SetIfAbsent</c> preserva valores fijados explícitamente
/// antes (p. ej. el redirect de <c>/swagger</c> no toca estas). No se toca <c>X-Trace-Id</c>
/// (correlación, 2.4 intacta).
/// </para>
/// </remarks>
public static class SecurityHeadersSetup
{
    /// <summary>CSP de datos: nada se carga, nada se enmarca, nada rebasea.</summary>
    internal const string ApiCsp =
        "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    /// <summary>
    /// CSP de la consola Swagger (rama solo alcanzable en Development). Relaja script/style por las
    /// necesidades de Swashbuckle; mantiene <c>frame-ancestors 'none'</c>.
    /// </summary>
    internal const string SwaggerUiCsp =
        "default-src 'self'; script-src 'self' 'unsafe-inline' 'unsafe-eval'; style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    /// <summary>Capacidades del navegador que la API nunca usa: deny explícito.</summary>
    internal const string PermissionsPolicyValue =
        "accelerometer=(), autoplay=(), camera=(), display-capture=(), " +
        "geolocation=(), gyroscope=(), hid=(), idle-detection=(), interest-cohort=(), " +
        "magnetometer=(), microphone=(), midi=(), payment=(), serial=(), usb=()";

    /// <summary>HSTS: un año + subdominios, sin preload (ver remarks). Solo Production+HTTPS.</summary>
    internal const string StrictTransportSecurityValue =
        "max-age=31536000; includeSubDomains";

    /// <summary>Clave de configuración de la allowlist CORS.</summary>
    internal const string CorsOriginsKey = "Security:Cors:AllowedOrigins";

    /// <summary>
    /// Registra la política CORS por allowlist desde <see cref="CorsOriginsKey"/> (una política
    /// DEFAULT con los orígenes literales configurados; sin configuración, la default permite
    /// cero orígenes — defecto seguro, el producto no inventa ninguno). La lectura de configuración
    /// es DIFERIDA (dentro del action de opciones, resuelto al primer request): así ven env vars
    /// del despliegue Y las fuentes que <c>WebApplicationFactory</c> añade al Build — mismo patrón
    /// y causa raíz documentada en 3.4. <c>WithOrigins([])</c> es legal: política que no permite
    /// nadie; allowlist literal, sin wildcard, sin credenciales implícitas.
    /// </summary>
    public static IServiceCollection AddFixedfyCors(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddCors(options =>
        {
            var origins = configuration
                .GetSection(CorsOriginsKey)
                .GetChildren()
                .Select(section => section.Value)
                .Where(origin => !string.IsNullOrWhiteSpace(origin))
                .Select(origin => origin!)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            options.AddDefaultPolicy(policy => policy.WithOrigins(origins));
        });

        return services;
    }

    /// <summary>
    /// Aplica la política default. Requests sin cabecera <c>Origin</c> (same-origin, curl, probes)
    /// son neutros; cross-origin fuera de la allowlist no recibe ACA (y los preflight fallidos
    /// quedan 403 por el propio middleware).
    /// </summary>
    public static WebApplication UseFixedfyCors(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseCors();
        return app;
    }

    /// <summary>
    /// Añade las cabeceras de seguridad a TODAS las respuestas. Debe ir ANTES del pipeline de
    /// errores (see remarks): el callback <c>OnStarting</c> queda inscrito primero y sobrevive a
    /// las reescrituras del ProblemDetails.
    /// </summary>
    public static WebApplication UseSecurityHeaders(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var isProduction = app.Environment.IsProduction();

        app.Use(async (context, next) =>
        {
            var response = context.Response;

            if (!response.HasStarted)
            {
                // La rama UI solo puede existir donde /swagger está mapeado (no-Production).
                var isSwaggerUi = !isProduction && IsSwaggerUiPath(context.Request.Path);
                var isHttps = context.Request.IsHttps;

                response.OnStarting(static (state) =>
                {
                    var (headers, production, https, swaggerUi) =
                        ((IHeaderDictionary, bool, bool, bool))state;

                    SetIfAbsent(headers, "X-Content-Type-Options", "nosniff");
                    SetIfAbsent(headers, "X-Frame-Options", "DENY");
                    SetIfAbsent(headers, "Referrer-Policy", "no-referrer");
                    SetIfAbsent(headers, "Permissions-Policy", PermissionsPolicyValue);
                    SetIfAbsent(headers, "Cross-Origin-Resource-Policy", "same-origin");
                    SetIfAbsent(headers, "X-Permitted-Cross-Domain-Policies", "none");
                    SetIfAbsent(headers, "Cross-Origin-Opener-Policy", "same-origin");
                    SetIfAbsent(headers, "Content-Security-Policy", swaggerUi ? SwaggerUiCsp : ApiCsp);

                    // HSTS (ASVS R4.1): Production + HTTPS exclusivamente (doble gate).
                    if (production && https)
                    {
                        SetIfAbsent(headers, "Strict-Transport-Security", StrictTransportSecurityValue);
                    }

                    return Task.CompletedTask;
                }, (response.Headers, isProduction, isHttps, isSwaggerUi));
            }

            await next();
        });

        return app;
    }

    /// <summary>
    /// La UI es el único documento HTML de la API: <c>/swagger</c> (redirect), <c>/swagger/</c> e
    /// <c>/swagger/index.html</c>. El documento OpenAPI (<c>/swagger/v1/swagger.json</c>) es DATOS
    /// y conserva la CSP estricta.
    /// </summary>
    private static bool IsSwaggerUiPath(PathString path)
        => path.HasValue
           && (string.Equals(path.Value, "/swagger", StringComparison.OrdinalIgnoreCase)
               || string.Equals(path.Value, "/swagger/", StringComparison.OrdinalIgnoreCase)
               || string.Equals(path.Value, "/swagger/index.html", StringComparison.OrdinalIgnoreCase));

    private static void SetIfAbsent(IHeaderDictionary headers, string name, string value)
    {
        // Una respuesta bien formada nunca trae cabeceras de seguridad duplicadas; si un
        // componente futuro las fija a propósito, gana lo explícito.
        if (!headers.ContainsKey(name))
        {
            headers[name] = value;
        }
    }
}
