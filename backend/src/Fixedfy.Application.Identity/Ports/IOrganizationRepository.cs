using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Repositorio del agregado <see cref="Organization"/> (raíz de tenancy, spec 003). Mismo patrón
/// que <see cref="IUserRepository"/>: ninguna implementación expone <c>DbContext</c> a Application
/// (AGENTS §2) y cada método de guardado vacía el <b>mismo</b> <c>DbContext</c> scoped compartido
/// por todos los repos de la petición.
/// </summary>
/// <remarks>
/// <para>
/// <b>Boundary transaccional H3</b> (design §2.2): los casos de uso que tocan dos agregados
/// (<c>Organization</c>+<c>User</c>, desviación documentada) trabajan sobre el contexto compartido
/// y ejecutan EXACTAMENTE UN <see cref="SaveChangesAsync"/> al final — una única transacción
/// implícita de EF que confirma o revoca ambos agregados (sin filas huérfanas ante fallo parcial).
/// El repositorio por el que se llama es indiferente: todos vacían el mismo contexto.
/// </para>
/// <para>
/// La unicidad global del slug y del usuario la arbitran los índices únicos de BD (F-05/F-01);
/// ante carrera, la implementación traduce la violación del índice a las excepciones tipadas de
/// este fichero (<see cref="OrganizationSlugConflictException"/> /
/// <see cref="UserIdentityConflictException"/>) para que el handler devuelva
/// <c>409 SlugTaken</c>/<c>409 EmailNotAvailable</c> — jamás un 500 (H13).
/// </para>
/// </remarks>
public interface IOrganizationRepository
{
    /// <summary>
    /// Lookup por slug global (provisioning: precomprobación de <c>SlugTaken</c>; el árbitro final
    /// ante carreras sigue siendo el índice único). Sin hijos.
    /// </summary>
    Task<Organization?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>Lookup por id, SIN la colección de membresías.</summary>
    Task<Organization?> GetByIdAsync(OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lookup por id INCLUYENDO las <see cref="Membership"/> (hijas solo vía raíz): es la carga
    /// para las mutaciones de miembros (<c>AddMembership</c>/<c>ApplyMemberChanges</c>/
    /// <c>CompleteFirstPasswordChange</c> evalúan invariantes sobre el agregado completo).
    /// </summary>
    Task<Organization?> GetByIdIncludingMembershipsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default);

    Task AddAsync(Organization organization, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Listado PAGINADO del directorio de usuarios de UNA organización (spec 003, US-5:
    /// <c>GET /api/v1/users</c>). El tenant lo impone el parámetro (que en Api sale del token);
    /// el filtro global de <see cref="Membership"/> (convención EF) es segunda barrera. Orden
    /// estable por <c>MembershipId</c> (clave única; el ORDER BY por <c>CreatedAt</c> —
    /// <c>DateTimeOffset</c>— no es traducible en el motor sandbox). Email en claro SOLO al Admin
    /// de la propia org (§8); nunca PII en logs ni diffs (H14).
    /// </summary>
    Task<IReadOnlyList<UserDirectoryEntry>> ListMembersAsync(
        OrganizationId organizationId,
        MembershipStatus? status,
        Role? role,
        int offset,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Total del directorio con los MISMOS filtros (cabecera <c>X-Total-Count</c>).</summary>
    Task<int> CountMembersAsync(
        OrganizationId organizationId,
        MembershipStatus? status,
        Role? role,
        CancellationToken cancellationToken = default);
}

/// <summary>Fila del directorio de usuarios de una organización (lectura; nunca PII en logs).</summary>
public sealed record UserDirectoryEntry(
    Guid UserId,
    Guid MembershipId,
    string Email,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt);

/// <summary>
/// Violación del índice único global de slug (<c>UX_Organizations_Slug</c>) durante el guardado
/// (H13): la carrera de dos provisiones concurrentes con el mismo slug. La traducción desde
/// <c>DbUpdateException</c> vive en Infrastructure (T4); Application solo captura este tipo y
/// devuelve <c>TenancyErrors.SlugTaken</c>.
/// </summary>
public sealed class OrganizationSlugConflictException : Exception
{
    public OrganizationSlugConflictException(Exception innerException)
        : base("The organization slug was concurrently taken (unique index violation)", innerException)
    {
    }
}

/// <summary>
/// Violación de la unicidad GLOBAL del usuario durante el guardado — email único en
/// <c>Users</c> o <c>Membership.UserId</c> único (<c>UX_Memberships_UserId</c>) — (F-01): dos
/// invitaciones/provisiones concurrentes con el mismo email. El handler devuelve
/// <c>TenancyErrors.EmailNotAvailable</c> (409 genérico, sin revelar la causa ni otra org).
/// </summary>
public sealed class UserIdentityConflictException : Exception
{
    public UserIdentityConflictException(Exception innerException)
        : base("The user identity (email/membership) is globally unique and was concurrently taken", innerException)
    {
    }
}
