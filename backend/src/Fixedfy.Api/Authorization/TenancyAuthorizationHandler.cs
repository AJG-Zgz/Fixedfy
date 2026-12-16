using System.Security.Claims;
using Fixedfy.Api.Endpoints;
using Fixedfy.Api.Middleware;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Fixedfy.Api.Authorization;

/// <summary>
/// Estado del resultado de autorización de una petición, compartido entre
/// <see cref="TenancyAuthorizationHandler"/> y <see cref="TenancyAuthorizationResultHandler"/>
/// (el segundo escribe el cuerpo del 403 con el código preciso sin exponer más información).
/// </summary>
public static class TenancyAuthorizationState
{
    /// <summary>Clave de <c>HttpContext.Items</c> con el snapshot resuelto (una lectura por petición, H12).</summary>
    public const string SnapshotItemKey = "Fixedfy.Authorization.MembershipSnapshot";

    /// <summary>Clave de <c>HttpContext.Items</c> con el MOTIVO del 403 (código corto de contrato).</summary>
    public const string FailureItemKey = "Fixedfy.Authorization.FailureCode";

    /// <summary>
    /// Registra el motivo del 403 respetando la prioridad de contratos (spec 004, D7/H-03):
    /// <c>PasswordChangeRequired</c> &gt; <c>TwoFactorRequired</c> &gt; <c>NoActiveMembership</c> &gt;
    /// <c>Forbidden</c>. Numeración interna (T5): password=4, 2FA=3, membership=2, permiso=1 — el
    /// ORDEN RELATIVO es el contrato: cambiar contraseña precede al enrolamiento de 2FA (S-01), el
    /// gate de 2FA domina sobre la ausencia de membership usable y sobre el permiso genérico.
    /// </summary>
    public static void RecordFailure(HttpContext httpContext, string code)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var current = httpContext.Items.TryGetValue(FailureItemKey, out var stored) ? stored as string : null;

        // Un mismo endpoint puede fallar varios requirements (p. ej. un Invited sin 2FA contra
        // /users falla gate de contraseña, gate de 2FA y permiso): el contrato de MAYOR prioridad
        // domina y no se sobreescribe (US-6 de 003 + precedencia D7 de 004).
        if (Priority(code) > Priority(current))
        {
            httpContext.Items[FailureItemKey] = code;
        }
    }

    private static int Priority(string? code) => code switch
    {
        FailureCodes.PasswordChangeRequired => 4,
        FailureCodes.TwoFactorRequired => 3,
        FailureCodes.NoActiveMembership => 2,
        FailureCodes.Forbidden => 1,
        _ => 0,
    };
}

/// <summary>Códigos cortos del contrato 403 de autorización (kebab al cliente vía extensión <c>code</c>).</summary>
public static class FailureCodes
{
    public const string Forbidden = "Forbidden";
    public const string PasswordChangeRequired = "PasswordChangeRequired";
    public const string TwoFactorRequired = "TwoFactorRequired";
    public const string NoActiveMembership = "NoActiveMembership";
}

/// <summary>
/// ÚNICO <see cref="IAuthorizationHandler"/> de tenancy: resuelve el snapshot de la membership del
/// token UNA vez por petición (D5/H12, por BD — los claims envejecidos no retienen acceso) y
/// resuelve los requirements de la política:
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DefaultDenyRequirement"/> NUNCA se satisface (C-01: el fallback deniega por
/// defecto y NO toca la base de datos — un host sin BD saneada queda denegado, no en 500).
/// </para>
/// <para>
/// Un usuario <c>Invited</c> contra un endpoint con política pasa el gate (falla → motivo
/// <c>PasswordChangeRequired</c>) y, si además falla el permiso, el RESULTADO sigue siendo
/// <c>PasswordChangeRequired</c> (prioridad de <see cref="TenancyAuthorizationState.RecordFailure"/>,
/// US-6). Fallo cerrado ante resolución fallida: sin BD el acceso se deniega (nunca se permite).
/// </para>
/// </remarks>
public sealed class TenancyAuthorizationHandler(
    IMembershipPermissionsResolver resolver,
    ILogger<TenancyAuthorizationHandler> logger) : IAuthorizationHandler
{
    /// <summary>
    /// Marca de los endpoints SINTÉTICOS de error que el enrutamiento crea para peticiones con
    /// body no bindeable (formato "NNN HTTP ..."); no ejecutan lógica de producto.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex SyntheticEndpointRegex =
        new(@"^\d{3} ", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        // Resource en minimal APIs es el HttpContext de la petición.
        if (context.Resource is not HttpContext httpContext)
        {
            return;
        }

        var pending = context.PendingRequirements.ToArray();
        var needsSnapshot = pending.OfType<ActiveMembershipRequirement>().Any()
            || pending.OfType<PasswordChangeGateRequirement>().Any()
            || pending.OfType<TwoFactorGateRequirement>().Any()
            || pending.OfType<PermissionRequirement>().Any();

        MembershipSnapshot? snapshot = null;
        if (needsSnapshot && httpContext.GetEndpoint() is not null)
        {
            snapshot = await ResolveSnapshotAsync(context.User, httpContext);
        }

        foreach (var requirement in pending)
        {
            switch (requirement)
            {
                // C-01 (afinado): el fallback deniega SOLO a los usuarios AUTENTICADOS sin política
                // explícita — exactamente el fallo estructural que C-01 exige (endpoint nuevo
                // olvidado ⇒ inaccesible). A los ANÓNIMOS no se les aplica: sus superficies son
                // los flujos NATURALES del enrutamiento — 404 en rutas no mapeadas (contrato 001),
                // 415 en el endpoint sintético "415 HTTP Unsupported Media Type" que .NET crea
                // cuando el body no se puede bindear (verificado con diagnóstico en runtime: el
                // routing selecciona ESE endpoint, sin AllowAnonymous, y el fallback lo convertía
                // en un challenge 401 en lugar del 415 del contrato). Los endpoints protegidos
                // reales producen SU 401 (challenge) mediante el DenyAnonymous de
                // RequireAuthenticatedUser de su propia política, no por la fallback.
                case DefaultDenyRequirement:
                    // Exenciones del fallback (ambas son superficies NATURALES del enrutamiento,
                    // no endpoints de producto): (a) petición sin endpoint ⇒ 404 del contrato 001;
                    // (b) el ENDPOINT SINTÉTICO que .NET crea cuando el body no se puede bindear
                    // (DisplayName "415 HTTP Unsupported Media Type", sin AllowAnonymous) — el
                    // fallback lo convertía en challenge 401 en lugar del 415 del contrato. Todo
                    // lo demás (autenticado sin política, anónimo en endpoint de producto sin
                    // AllowAnonymous) queda DENEGADO: fail-closed (C-01/C-02).
                    if (httpContext.GetEndpoint() is null
                        || (httpContext.GetEndpoint()!.DisplayName is { } displayName
                            && SyntheticEndpointRegex.IsMatch(displayName)))
                    {
                        context.Succeed(requirement);
                    }

                    break;

                case ActiveMembershipRequirement:
                    if (IsUsableMembership(snapshot))
                    {
                        context.Succeed(requirement);
                    }
                    else
                    {
                        TenancyAuthorizationState.RecordFailure(httpContext, FailureCodes.NoActiveMembership);
                        context.Fail();
                    }

                    break;

                case PasswordChangeGateRequirement:
                    var exempt = httpContext.GetEndpoint()?.Metadata
                        .GetMetadata<SkipPasswordChangeGateMetadata>() is not null;
                    if (exempt || snapshot is { PasswordChangeRequired: false })
                    {
                        context.Succeed(requirement);
                    }
                    else
                    {
                        TenancyAuthorizationState.RecordFailure(httpContext, FailureCodes.PasswordChangeRequired);
                        context.Fail();
                    }

                    break;

                case TwoFactorGateRequirement:
                    // Spec 004 (H-03): el flag del snapshot lo proyecta Application por petición con
                    // el estado 2FA REAL de BD (TwoFactorGateEvaluator); la exención es metadata
                    // PROPIA del endpoint (nunca la del password-gate). Un endpoint sin exención ni
                    // política ni este requisito ya queda denegado por el fallback (C-01/C-02).
                    var twoFactorExempt = httpContext.GetEndpoint()?.Metadata
                        .GetMetadata<SkipTwoFactorGateMetadata>() is not null;
                    if (twoFactorExempt || snapshot is { TwoFactorRequired: false })
                    {
                        context.Succeed(requirement);
                    }
                    else
                    {
                        TenancyAuthorizationState.RecordFailure(httpContext, FailureCodes.TwoFactorRequired);
                        context.Fail();
                    }

                    break;

                case PermissionRequirement permission:
                    if (Fixedfy.Application.Identity.Ports.PermissionPolicy.Evaluate(snapshot, permission.Permission))
                    {
                        context.Succeed(requirement);
                    }
                    else
                    {
                        TenancyAuthorizationState.RecordFailure(httpContext, FailureCodes.Forbidden);
                        context.Fail();
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Membership usable: fila de la organización del token, estado Active/Invited y organización
    /// activa. Un token válido de usuario DESACTIVADO resuelve su fila pero no es usable (US-4).
    /// </summary>
    private static bool IsUsableMembership(MembershipSnapshot? snapshot) =>
        snapshot is { OrganizationIsActive: true, Status: "Active" or "Invited" };

    /// <summary>
    /// Resuelve el snapshot por petición (una única lectura en BD): sub + tenant_id SOLO del
    /// token autenticado; sin claims válidos ⇒ null (fallo cerrado). Cachea en Items para que
    /// los N requirements de la política compartan la misma lectura.
    /// </summary>
    private async Task<MembershipSnapshot?> ResolveSnapshotAsync(
        ClaimsPrincipal user,
        HttpContext httpContext)
    {
        if (httpContext.Items.TryGetValue(TenancyAuthorizationState.SnapshotItemKey, out var cached))
        {
            return cached as MembershipSnapshot;
        }

        MembershipSnapshot? snapshot = null;

        if (user.Identity?.IsAuthenticated == true
            && Guid.TryParse(user.FindFirst(AuthEndpoints.UserIdClaim)?.Value, out var userId)
            && userId != Guid.Empty
            && Guid.TryParse(user.FindFirst(AuthEndpoints.TenantIdClaim)?.Value, out var tenantId)
            && tenantId != Guid.Empty)
        {
            try
            {
                snapshot = await resolver.ResolveSnapshotAsync(UserId.From(userId), tenantId, httpContext.RequestAborted);
            }
            catch (Exception exception)
            {
                // Fail-closed (H1/D5): si la resolución en BD falla, el acceso se DENIEGA (nunca
                // se permite con claims envejecidos). El 403 sale por el requirement pendiente.
                // BK-08 (AUD-01): el fallo queda REGISTRADO — durante un outage todos los
                // endpoints autenticados devuelven 403 y sin este log el operador no tendría
                // rastro. Sin PII: solo el tipo del error; la correlación completa
                // (traceId/userId/tenantId) la aporta el enriquecedor Serilog del request,
                // igual que en ValidationBehavior. La decisión ni la respuesta cambian.
                logger.LogError(
                    exception,
                    "Resolución de membership para autorización fallida: acceso DENEGADO (fail-closed). TraceId={TraceId} ErrorType={ErrorType}",
                    httpContext.Items.TryGetValue(TraceCorrelationMiddleware.ItemKey, out var storedTraceId)
                        ? storedTraceId as string
                        : null,
                    exception.GetType().Name);
                snapshot = null;
            }
        }

        httpContext.Items[TenancyAuthorizationState.SnapshotItemKey] = snapshot;
        return snapshot;
    }
}
