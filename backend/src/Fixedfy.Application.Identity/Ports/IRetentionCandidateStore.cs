using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Lecturas de plataforma para el job de retención (spec 004, US-8/H-10) y para el borrado
/// self-service <c>DELETE /me</c> (US-7/H-07/H-17). Ambos flujos necesitan ver TODAS las
/// memberships del usuario —incluidas las de organizaciones distintas a la del token o de un
/// usuario ya desactivado—, que el filtro global de tenant de <c>Membership</c> oculta; y
/// cargar la raíz <c>Organization</c> CON sus memberships para MUTARlas vía la raíz (H-08:
/// hijas solo vía raíz). Ninguna implementación expone <c>DbContext</c> a Application (AGENTS §2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Camino autorizado exento (H1/H-10, entrega a BE-03)</b>: las implementaciones usan
/// <c>IgnoreQueryFilters</c> en las consultas de <c>Memberships</c> y DEBEN figurar con su FQN en
/// la allowlist del escáner con comentario justificativo y test guardián (patrón de
/// <c>DefaultMembershipResolver</c>, spec 003). Application jamás llama a este puerto con un id
/// de usuario distinto del propio actor (self-service) o de un candidato del job (sistema).
/// </para>
/// <para>
/// <b>S-03</b>: <see cref="GetMembershipStatesAsync"/> se usa como RE-LECTURA fresca dentro de la
/// ventana de la transacción del tick (y del borrado): el handler re-valida el estado vigente de
/// todas las memberships ANTES de mutar; el commit es el <c>SaveChanges</c> único (H3).
/// </para>
/// </remarks>
public interface IRetentionCandidateStore
{
    /// <summary>
    /// Ids de los usuarios CANDIDATOS a anonimización por retención: inactivos, no anonimizados
    /// aún, con al menos una membership y TODAS sus memberships <c>Deactivated</c> con
    /// <c>DeactivatedAt &lt;= <paramref name="deactivatedOnOrBeforeUtc"/></c> (umbral estricto
    /// ≥Days, US-8). La exención del filtro global vive en la implementación (BE-03).
    /// </summary>
    Task<IReadOnlyList<RetentionCandidate>> GetCandidatesAsync(
        DateTimeOffset deactivatedOnOrBeforeUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Estado VIGENTE de todas las memberships del usuario (fresca, sin filtro de tenant):
    /// descubrimiento de organizaciones para <c>DELETE /me</c> y re-validación S-03 del tick.
    /// </summary>
    Task<IReadOnlyList<UserMembershipState>> GetMembershipStatesAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Carga la raíz <see cref="Organization"/> CON TODAS sus memberships (sin filtro de tenant)
    /// y TRACKED (mutable) para que el handler desactive memberships vía la raíz
    /// (<c>SetStatus</c>, que evalúa el invariante de último admin y emite los eventos).
    /// </summary>
    Task<Organization?> GetOrganizationForSystemMutationsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default);
}

/// <summary>Candidato del job de retención (id global del usuario; sin datos de identidad).</summary>
public sealed record RetentionCandidate(Guid UserId);

/// <summary>
/// Fila de estado de una membership del usuario (lectura de plataforma; sin PII). Alimenta el
/// export US-6 (con <see cref="OrganizationName"/>), el descubrimiento de organizaciones y la
/// re-validación S-03.
/// </summary>
public sealed record UserMembershipState(
    Guid MembershipId,
    Guid OrganizationId,
    string OrganizationName,
    string Role,
    string Status,
    bool OrganizationIsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? DeactivatedAt);
