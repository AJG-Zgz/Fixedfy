using System.Diagnostics;
using Fixedfy.Api.Middleware;
using Serilog.Core;
using Serilog.Events;

namespace Fixedfy.Api.Logging;

/// <summary>
/// Enriquecedor Serilog con los identificadores técnicos de correlación
/// (<c>traceId</c>, <c>tenantId</c>, <c>userId</c>) cuando el contexto los provee.
/// </summary>
/// <remarks>
/// Límites de seguridad (AGENTS.md §3/§10/§15, OWASP "logs sin PII ni secretos"):
/// <list type="bullet">
/// <item>Nunca se enriquece con email, nombre, teléfono ni claims de contacto.</item>
/// <item><b>BE-01 (auditoría 10.2)</b>: <c>tenantId</c> y <c>userId</c> se leen SOLO de claims de
/// una identidad <b>autenticada</b> — mismo criterio de autoridad que <c>JwtTenantContext</c>.
/// El fallback anterior a la cabecera <c>X-Tenant-Slug</c> quedó SUPRIMIDO: un anónimo podía
/// envenenar la atribución en el SIEM (el cliente nunca es autoridad, AGENTS §15), el valor era
/// además semánticamente falso (un slug, no el Guid del claim) y no aportaba diagnóstico útil
/// porque el guard de consistencia (3.5) ya deniega toda cabecera huérfana o no coincidente con
/// 403 — un evento de log con tenantId ausente junto a un 403 ES el indicador correcto.
/// El enriquecido con JWT real llega en la spec 002 sobre los mismos claims.</item>
/// <item>Todo valor se limita a un conjunto seguro de caracteres y longitud acotada, para impedir
/// que un cliente inyecte líneas de log falsas o rellene el sink.</item>
/// </list>
/// </remarks>
public sealed class CorrelationEnricher : ILogEventEnricher
{
    internal const string TraceIdProperty = "traceId";
    internal const string TenantIdProperty = "tenantId";
    internal const string UserIdProperty = "userId";

    private const int MaxIdLength = 128;

    private static readonly string[] TenantClaimNames = ["tenant_id", "tenantid"];
    private static readonly string[] UserClaimNames = ["sub", "nameid"];

    private readonly IHttpContextAccessor _httpContextAccessor;

    public CorrelationEnricher(IHttpContextAccessor httpContextAccessor)
        => _httpContextAccessor = httpContextAccessor
            ?? throw new ArgumentNullException(nameof(httpContextAccessor));

    /// <inheritdoc />
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        var context = _httpContextAccessor.HttpContext;
        if (context is null)
        {
            return;
        }

        TryAdd(logEvent, propertyFactory, TraceIdProperty, ResolveTraceId(context));

        // Autoridad = identidad autenticada (BE-01): sin token, cero atribución de tenant/usario.
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        TryAdd(logEvent, propertyFactory, TenantIdProperty, ResolveFirstClaim(context, TenantClaimNames));
        TryAdd(logEvent, propertyFactory, UserIdProperty, ResolveFirstClaim(context, UserClaimNames));
    }

    private static string? ResolveTraceId(HttpContext context)
    {
        if (context.Items.TryGetValue(TraceCorrelationMiddleware.ItemKey, out var stored)
            && stored is string storedTraceId)
        {
            var fromItem = Sanitize(storedTraceId);
            if (fromItem is not null)
            {
                return fromItem;
            }
        }

        var activityTraceId = Activity.Current?.TraceId;
        return activityTraceId is null || activityTraceId.Value == default
            ? null
            : activityTraceId.Value.ToHexString();
    }

    private static string? ResolveFirstClaim(HttpContext context, IReadOnlyList<string> claimNames)
    {
        foreach (var claimName in claimNames)
        {
            var fromClaim = Sanitize(context.User.FindFirst(claimName)?.Value);
            if (fromClaim is not null)
            {
                return fromClaim;
            }
        }

        return null;
    }

    /// <summary>
    /// Descarta (no trunca) cualquier valor con caracteres de control o sobredimensionado: mejor
    /// perder el identificador que permitir forja de entradas de log.
    /// </summary>
    private static string? Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var candidate = value.Trim();
        if (candidate.Length is 0 or > MaxIdLength)
        {
            return null;
        }

        foreach (var character in candidate)
        {
            if (char.IsControl(character) || character is '"' or '\\' or '{' or '}' or ':')
            {
                return null;
            }
        }

        return candidate;
    }

    private static void TryAdd(
        LogEvent logEvent,
        ILogEventPropertyFactory propertyFactory,
        string name,
        string? value)
    {
        if (value is null || logEvent.Properties.ContainsKey(name))
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(name, value));
    }
}
