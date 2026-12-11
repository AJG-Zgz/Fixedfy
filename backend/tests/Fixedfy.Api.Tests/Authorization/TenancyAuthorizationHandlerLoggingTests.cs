using Fixedfy.Api.Authorization;
using Fixedfy.Api.Middleware;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using Xunit;

namespace Fixedfy.Api.Tests.Authorization;

/// <summary>
/// BK-08 (AUD-01): el fail-closed del handler de autorización REGISTRA el error con
/// <see cref="ILogger"/> — durante un outage todos los endpoints autenticados devuelven 403 y,
/// sin este log, el operador no tendría rastro. La decisión fail-closed y el código de
/// respuesta NO cambian: resolver que lanza ⇒ petición autenticada denegada + evento de log
/// (sin PII; la correlación traceId/userId/tenantId la aporta el enriquecedor Serilog del
/// request). Se usa un logger espiado propio: sin dependencias nuevas (AGENTS §9).
/// </summary>
public sealed class TenancyAuthorizationHandlerLoggingTests
{
    private const string TraceIdMarker = "0af7651916cd43dd8448eb211c80319c";

    [Fact]
    public async Task HandleAsync_ResolverThrows_DeniesAuthenticatedRequestAndLogsError()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.SetEndpoint(new Endpoint(_ => Task.CompletedTask, EndpointMetadataCollection.Empty, "test-endpoint"));
        httpContext.Items[TraceCorrelationMiddleware.ItemKey] = TraceIdMarker;

        var logger = new CapturingLogger();
        var handler = new TenancyAuthorizationHandler(new ThrowingResolver(), logger);
        var context = new AuthorizationHandlerContext(
            [new ActiveMembershipRequirement()],
            CreateAuthenticatedPrincipal(),
            httpContext);

        await handler.HandleAsync(context);

        // La petición AUTENTICADA queda DENEGADA (fail-closed intacto): requirement no satisfecho
        // y motivo de contrato NoActiveMembership (el snapshot no llegó a resolverse).
        Assert.True(context.HasFailed);
        Assert.False(context.HasSucceeded);
        Assert.Equal(FailureCodes.NoActiveMembership, httpContext.Items[TenancyAuthorizationState.FailureItemKey]);

        // BK-08: el error se emitió (nivel Error, con la excepción y el traceId disponible).
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.NotNull(entry.Exception);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("fail-closed", entry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("InvalidOperationException", entry.Message, StringComparison.Ordinal);
        Assert.Contains(TraceIdMarker, entry.Message, StringComparison.Ordinal);
    }

    /// <summary>Negativo: una resolución SIN excepción (membership inexistente ⇒ null) deniega
    /// igual pero NO es un fallo operativo — no emite Error (solo los fallos reales se registran).</summary>
    [Fact]
    public async Task HandleAsync_ResolverReturnsNull_DeniesWithoutErrorLog()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.SetEndpoint(new Endpoint(_ => Task.CompletedTask, EndpointMetadataCollection.Empty, "test-endpoint"));

        var logger = new CapturingLogger();
        var handler = new TenancyAuthorizationHandler(new NullResolver(), logger);
        var context = new AuthorizationHandlerContext(
            [new ActiveMembershipRequirement()],
            CreateAuthenticatedPrincipal(),
            httpContext);

        await handler.HandleAsync(context);

        Assert.True(context.HasFailed);
        Assert.Equal(FailureCodes.NoActiveMembership, httpContext.Items[TenancyAuthorizationState.FailureItemKey]);
        Assert.Empty(logger.Entries);
    }

    private static ClaimsPrincipal CreateAuthenticatedPrincipal()
        => new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim("sub", Guid.NewGuid().ToString()),
                new Claim("tenant_id", Guid.NewGuid().ToString()),
            },
            authenticationType: "Test"));

    /// <summary>Resolver que simula el fallo del almacén (outage de BD) del escenario BK-08.</summary>
    private sealed class ThrowingResolver : IMembershipPermissionsResolver
    {
        public Task<MembershipSnapshot?> ResolveSnapshotAsync(
            UserId userId, Guid tenantId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("BD caída simulada (BK-08)");

        public Task<bool> HasPermissionAsync(
            UserId userId, Guid tenantId, string permission, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }

    /// <summary>Resolver que reproduce el contrato sin excepción: membership no resoluble ⇒ null.</summary>
    private sealed class NullResolver : IMembershipPermissionsResolver
    {
        public Task<MembershipSnapshot?> ResolveSnapshotAsync(
            UserId userId, Guid tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult<MembershipSnapshot?>(null);

        public Task<bool> HasPermissionAsync(
            UserId userId, Guid tenantId, string permission, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    /// <summary>Logger espiado: captura nivel, mensaje formateado y excepción de cada evento.</summary>
    private sealed class CapturingLogger : ILogger<TenancyAuthorizationHandler>
    {
        private readonly List<LogEntry> _entries = [];

        public IReadOnlyList<LogEntry> Entries => _entries;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }
}
