using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="Organization"/> (raíz de tenancy, spec 003). Mismo
/// patrón que <see cref="EfUserRepository"/>: todos los repos comparten el <c>DbContext</c>
/// scoped de la petición, de modo que el guardado final de un caso de uso (boundary transaccional
/// único, H3) vacía TODOS los agregados tocados en una sola transacción implícita.
/// </summary>
/// <remarks>
/// <para>
/// La unicidad global (slug, usuario) la arbitran los índices únicos de BD (F-05/F-01). Este
/// repositorio TRADUCE la violación del índice a las excepciones tipadas del puerto
/// (<see cref="OrganizationSlugConflictException"/> / <see cref="UserIdentityConflictException"/>)
/// para que el handler devuelva <c>409 SlugTaken</c>/<c>409 EmailNotAvailable</c> — jamás un 500
/// (H13). Los códigos de motor viven SOLO aquí (AGENTS §2: Application no conoce EF ni motores).
/// </para>
/// <para>
/// La carga de la raíz con <c>Include(Memberships)</c> es OBLIGATORIA para las mutaciones de
/// miembros: <c>AddMembership</c>/<c>ApplyMemberChanges</c>/<c>CompleteFirstPasswordChange</c>
/// evalúan invariantes (miembro duplicado, último admin) sobre el agregado completo.
/// </para>
/// </remarks>
public sealed class EfOrganizationRepository(FixedfyDbContext dbContext) : IOrganizationRepository
{
    public Task<Organization?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
        => dbContext.Organizations
            .FirstOrDefaultAsync(organization => (string)organization.Slug == slug, cancellationToken);

    public Task<Organization?> GetByIdAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => dbContext.Organizations
            .FirstOrDefaultAsync(organization => organization.Id == organizationId, cancellationToken);

    public Task<Organization?> GetByIdIncludingMembershipsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default)
        => dbContext.Organizations
            .Include(organization => organization.Memberships)
            .FirstOrDefaultAsync(organization => organization.Id == organizationId, cancellationToken);

    public async Task AddAsync(Organization organization, CancellationToken cancellationToken = default)
        => await dbContext.Organizations.AddAsync(organization, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// El filtro global de <see cref="Membership"/> (enraizado en <c>CurrentTenantId</c>) es la
    /// segunda barrera y coincide con el parámetro explícito (AGENTS §15). JOIN con
    /// <c>Users</c> (entidad sin filtro: el vínculo es el FK) para el email del directorio.
    /// Sin <c>IgnoreQueryFilters</c> (escáner H1).
    /// </remarks>
    public async Task<IReadOnlyList<UserDirectoryEntry>> ListMembersAsync(
        OrganizationId organizationId,
        MembershipStatus? status,
        Role? role,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        // Orden/paginación SOBRE LAS ENTIDADES (antes del Select del DTO): EF Core 8 no traduce
        // composición (OrderBy/Skip/Take) tras una proyección a tipo no-entidad. Orden por
        // MembershipId (PK única): el ORDER BY sobre CreatedAt (DateTimeOffset) NO es traducible
        // en SQLite (motor sandbox) y la paginación exigiría un orden TOTAL estable; la clave
        // única lo garantiza en los tres motores sin funciones específicas.
        var memberships = dbContext.Memberships
            .Where(membership => membership.OrganizationId == organizationId);

        if (status is { } statusFilter)
        {
            memberships = memberships.Where(membership => (string)membership.Status == statusFilter.Value);
        }

        if (role is { } roleFilter)
        {
            memberships = memberships.Where(membership => (string)membership.Role == roleFilter.Value);
        }

        var page = memberships
            .OrderBy(membership => membership.Id)
            .Skip(offset)
            .Take(limit);

        return await (from membership in page
                      join user in dbContext.Users
                          on membership.UserId equals user.Id
                      select new UserDirectoryEntry(
                          membership.UserId.Value,
                          membership.Id.Value,
                          user.Email.Value,
                          membership.Role.Value,
                          membership.Status.Value,
                          membership.CreatedAt,
                          membership.ActivatedAt))
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> CountMembersAsync(
        OrganizationId organizationId,
        MembershipStatus? status,
        Role? role,
        CancellationToken cancellationToken = default)
    {
        var memberships = dbContext.Memberships
            .Where(membership => membership.OrganizationId == organizationId);

        if (status is { } statusFilter)
        {
            memberships = memberships.Where(membership => (string)membership.Status == statusFilter.Value);
        }

        if (role is { } roleFilter)
        {
            memberships = memberships.Where(membership => (string)membership.Role == roleFilter.Value);
        }

        return memberships.CountAsync(cancellationToken);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (TryGetUniqueViolation(exception, out var constraint))
        {
            // H13/F-05 (T6, carrera de slug/email vía pipeline real): EF NO revierte el estado de
            // las entidades tras un save fallido — el contexto scoped conserva los INSERT como
            // Added. El save de auditoría posterior del pipeline MediatR (AuditingBehavior →
            // EfAuditLogger sobre el MISMO contexto) reintentaría esos INSERT rechazados, volvería
            // a violar el índice único (o la FK de las hijas, si solo la raíz quedó en
            // DbUpdateException.Entries) y convertiría el 409 del contrato en un 500. Se separan
            // del change tracker TODAS las entidades pendientes de ALTA: el save fue una única
            // transacción con rollback íntegro (nada se confirmó), así que ninguna debe
            // reinsertarse — el 409 sube limpio, sin filas huérfanas (H3) ni estado pendiente.
            foreach (var entry in dbContext.ChangeTracker.Entries()
                         .Where(tracked => tracked.State == EntityState.Added))
            {
                entry.State = EntityState.Detached;
            }

            if (IsSlugViolation(exception, constraint))
            {
                throw new OrganizationSlugConflictException(exception);
            }

            // Users.Email (UX_Users_Email) o Memberships.UserId (UX_Memberships_UserId): el
            // contrato de Application es UNÍVOCO (F-01) — 409 EmailNotAvailable genérico sin causa.
            throw new UserIdentityConflictException(exception);
        }
    }

    /// <summary>
    /// Discrimina la violación de SLUG con tres señales (ninguna es SQL crudo): el nombre del
    /// índice o de la columna en el mensaje del motor (SQL Server incluye el índice; Sqlite
    /// menciona la columna) o la ENTIDAD fallida reportada por <see cref="DbUpdateException.Entries"/>
    /// (agnóstico de motor). Sin señal concluyente se clasifica como identidad de usuario (F-01).
    /// </summary>
    private static bool IsSlugViolation(DbUpdateException exception, string constraint) =>
        constraint.Contains("UX_Organizations_Slug", StringComparison.OrdinalIgnoreCase)
        || constraint.Contains("Organizations.Slug", StringComparison.OrdinalIgnoreCase)
        || (exception.Entries?.Any(entry => entry.Entity is Organization) ?? false);

    /// <summary>
    /// Reconoce la violación de unicidad del motor ACTIVO sin SQL crudo: SQL Server 2601/2627 (el
    /// mensaje incluye el nombre del índice), Postgres SQLSTATE 23505
    /// (<see cref="NpgsqlException.ConstraintName"/>) y Sqlite (SQLITE_CONSTRAINT: código 19 con
    /// extended 2067 = SQLITE_CONSTRAINT_UNIQUE; el mensaje incluye el nombre del índice) —
    /// Sqlite está admitido SOLO en sandbox (composición 3.4) y allí la carrera debe traducirse a
    /// 409 y no a un 500 (H13). Los motores pueden envolver la víctima (DbUpdateException →
    /// SqlException/PostgresException/SqliteException), así que la búsqueda es recursiva por el
    /// árbol de inner exceptions. Cualquier otro error NO se traduce: se propaga intacto.
    /// </summary>
    private static bool TryGetUniqueViolation(Exception? exception, out string constraint)
    {
        switch (exception)
        {
            case SqlException sqlException when sqlException.Number is 2601 or 2627:
                constraint = sqlException.Message;
                return true;
            case PostgresException postgresException when postgresException.SqlState == "23505":
                constraint = postgresException.ConstraintName ?? postgresException.MessageText;
                return true;
            case Microsoft.Data.Sqlite.SqliteException sqliteException
                when sqliteException.SqliteErrorCode == 19:
                // SQLITE_CONSTRAINT: el mensaje lleva el índice ("UNIQUE constraint failed:
                // Organizations.Slug" o el nombre del índice con extended code 2067).
                constraint = sqliteException.Message;
                return true;
            case { InnerException: not null }:
                return TryGetUniqueViolation(exception.InnerException, out constraint);
            default:
                constraint = string.Empty;
                return false;
        }
    }
}
