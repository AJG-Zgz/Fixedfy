using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Resuelve la membership usable del usuario (spec 003, D4/H1): el tenant activo y el rol viven
/// en <see cref="Fixedfy.Domain.Identity.Membership"/>, nunca en el cliente ni en
/// <c>User.TenantId</c> (F-02). Devuelve la membership con estado <c>Active</c> — u
/// <c>Invited</c> para el flujo del primer cambio de contraseña (US-6) — de una organización
/// activa; <see langword="null"/> significa "sin membership usable" (login/refresh ⇒
/// <c>403 NoActiveMembership</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Ruta de plataforma (H1, design §2.9)</b>: se invoca ANTES de que exista contexto de tenant
/// (login, refresh, primer cambio de contraseña), por lo que su implementación resuelve por
/// <c>UserId</c> sin filtro global — el filtro con contexto nulo devolvería 0 filas — y queda
/// declarada como camino autorizado exento en la allowlist del escáner de
/// <c>IgnoreQueryFilters</c>, con el comentario justificativo en el código de la implementación.
/// </para>
/// <para>
/// En MVP un usuario pertenece a una sola organización (índice único global de
/// <c>Membership.UserId</c>), de modo que la resolución devuelve como mucho una fila.
/// </para>
/// </remarks>
public interface IMembershipResolver
{
    /// <summary>
    /// Snapshot de la membership usable del usuario, o <see langword="null"/> si no la hay.
    /// </summary>
    Task<MembershipSnapshot?> ResolveAsync(UserId userId, CancellationToken cancellationToken = default);
}
