namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Lectura del ROL EFECTIVO del actor dentro del tenant (spec 007, US-1/D2; snapshot de
/// membership de 003). PATRÓN de <see cref="IIncidentAuditLogger"/>: puerto PROPIO del contexto
/// Ticketing porque NO referencia a Identity (AGENTS §3, plan §1) — Infrastructure (T3) lo
/// implementa proyectando la membership activa del usuario (delegando en el snapshot de 003) y
/// devuelve el valor canónico del rol. La MATRIZ de roles D2 de transiciones la evalúa
/// Application (<see cref="Commands.TransitionIncidentCommandHandler"/>) con este dato: Domain no
/// conoce roles (recibe los flags <c>canConfirmClose</c>/<c>canReopen</c> ya resueltos, T1).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento y fail-closed (AGENTS §15)</b>: <see langword="null"/> significa "sin membership
/// ACTIVA en la organización indicada" (incluye ids ajenos, memberships desactivadas,
/// organizaciones inactivas y roles fuera del catálogo). El handler lo trata como "sin perfil
/// completo" → 403 fail-closed: jamás se deriva autorización de un valor no confiable.
/// </para>
/// <para>
/// <b>Sin caché</b> (patrón de 003 H12): una caché rompería la revocación inmediata ante
/// <c>MemberDeactivated</c>/<c>MemberRoleChanged</c>; la lectura es por petición.
/// </para>
/// </remarks>
public interface ITenantRoleReader
{
    /// <summary>
    /// Rol efectivo del usuario DENTRO de la organización indicada, con los valores canónicos de
    /// <see cref="TenantRoles"/> (<c>TenantAdmin</c>/<c>Agent</c>/<c>Reporter</c>), o
    /// <see langword="null"/> si no hay membership activa (fail-closed). Solo lectura.
    /// </summary>
    Task<string?> GetEffectiveRoleAsync(Guid userId, Guid organizationId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Valores canónicos del rol de membership (spec 003 §2) que la implementación de Infrastructure
/// DEBE emitir. Constantes duplicadas AQUI — y no referenciadas desde Identity — porque el
/// contexto Ticketing no referencia a Identity (AGENTS §3); el test de tests del proyecto puede
/// asertar la paridad con el catálogo de 003 ante cualquier drift.
/// </summary>
public static class TenantRoles
{
    public const string TenantAdmin = "TenantAdmin";
    public const string Agent = "Agent";
    public const string Reporter = "Reporter";
}
