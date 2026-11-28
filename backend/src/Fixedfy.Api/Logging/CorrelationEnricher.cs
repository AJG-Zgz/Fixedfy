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
/// Límites de seguridad (AGENTS.md §3/§10, OWASP "logs sin PII ni secretos"):
/// <list type="bullet">
/// <item>Nunca se enriquece con email, nombre, teléfono ni claims de contacto.</item>
/// <item><c>tenant_id</c>/<c>sub</c> se leen de la identidad autenticada. El header
/// <c>X-Tenant-Slug</c> es último recurso y SOLO para diagnóstico: no es fuente de autoridad para
/// autorización (AGENTS.md §15). El enriquecido con JWT real llega en la spec 002.</item>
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
    private const string TenantSlugHeader = "X-Tenant-Slug";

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
        TryAdd(logEvent, propertyFactory, TenantIdProperty, ResolveFirst(context, TenantClaimNames, TenantSlugHeader));
        TryAdd(logEvent, propertyFactory, UserIdProperty, ResolveFirst(context, UserClaimNames, headerName: null));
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

    private static string? ResolveFirst(
        HttpContext context,
        IReadOnlyList<string> claimNames,
        string? headerName)
    {
        foreach (var claimName in claimNames)
        {
            var fromClaim = Sanitize(context.User.FindFirst(claimName)?.Value);
            if (fromClaim is not null)
            {
                return fromClaim;
            }
        }

        return headerName is null ? null : Sanitize(context.Request.Headers[headerName].ToString());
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
