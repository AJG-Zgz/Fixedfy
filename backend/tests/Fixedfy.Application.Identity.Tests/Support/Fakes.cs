using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Ports;

using DateTimeProvider = Fixedfy.Domain.Abstractions.IDateTimeProvider;
using IQuotaGuard = Fixedfy.Application.Ports.IQuotaGuard;

using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using MediatR;

namespace Fixedfy.Application.Identity.Tests.Support;

public sealed class FakeClock : DateTimeProvider
{
    public FakeClock(DateTimeOffset now) => UtcNow = now;

    public DateTimeOffset UtcNow { get; private set; }

    public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
}

public sealed class FakePasswordHasher : IPasswordHasher
{
    public string Hash(string password) => "H:" + password;

    public bool Verify(string password, string hash) => hash == Hash(password);
}

public sealed class InMemoryUserRepository(params User[] users) : IUserRepository
{
    private readonly List<User> _users = [.. users];

    public Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(u => u.Email.Value == normalizedEmail));

    public Task<User?> GetByIdAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(u => u.Id == userId));

    public Task AddAsync(User user, CancellationToken cancellationToken = default)
    {
        _users.Add(user);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class InMemoryRefreshTokenStore : IRefreshTokenStore
{
    public List<RefreshToken> Tokens { get; } = [];

    /// <summary>
    /// Excepción que lanza <see cref="SaveChangesAsync"/> al invocarse (simula la pérdida de una
    /// carrera de rotación traducida a <see cref="RefreshTokenConcurrencyException"/>, CO-004).
    /// </summary>
    public Exception? SaveChangesFailure { get; set; }

    /// <summary>
    /// SEC-RES-001: si es <c>true</c>, <see cref="SaveChangesFailure"/> se lanza UNA sola vez y el
    /// siguiente guardado tiene éxito (el handler reintenta sobre un almacén ya estable).
    /// </summary>
    public bool SaveChangesFailureOnce { get; set; }

    /// <summary>
    /// SEC-RES-001: opt-in. Al fallar el guardado, REVIERTE las revocaciones pendientes del
    /// llamador (el UPDATE perdedor no persistió, igual que el almacén EF con entradas
    /// desacopladas) y ejecuta <see cref="ConcurrencyWinnerAction"/> — el escritor concurrente
    /// ganador (p. ej. la rotación revoca el token) — antes de lanzar. Así la re-lectura del
    /// handler refleja el estado persistido real, no la mutación en memoria del perdedor.
    /// Opt-in para no alterar el comportamiento que comparten el resto de tests.
    /// </summary>
    public bool RevertPendingRevokeOnConcurrencyFailure { get; set; }

    /// <summary>Acción del ganador de la carrera, ejecutada tras revertir (p. ej. rotación).</summary>
    public Action? ConcurrencyWinnerAction { get; set; }

    /// <summary>
    /// TOCTOU-1 (8.12): opt-in. Acción del escritor concurrente ganador que se ejecuta DESPUÉS de
    /// cada guardado EXITOSO del llamador (p. ej. la rotación confirma el INSERT del hijo justo
    /// después del save del logout-all). Reproduce la ventana donde el INSERT aterriza tras el
    /// último save del perdedor, invisible para su <c>RevokeAllForUserAsync</c> previo.
    /// </summary>
    public Action? PostSaveWinnerAction { get; set; }

    /// <summary>
    /// Rotación atómica (change `identity-refresh-atomic-rotation`): número de invocaciones a
    /// <see cref="SaveChangesAsync"/>. Una rotación exitosa debe usar exactamente UNA.
    /// </summary>
    public int SaveChangesCalls { get; private set; }

    /// <summary>
    /// Rotación atómica: número de tokens presentes en <see cref="Tokens"/> EN el último
    /// <see cref="SaveChangesAsync"/>. Permite verificar que el hijo ya estaba trackeado en el
    /// único commit de la rotación (análogo a estar en el change tracker de EF).
    /// </summary>
    public int TokenCountAtLastSave { get; private set; }

    private readonly Dictionary<RefreshTokenId, (DateTimeOffset? RevokedAt, string? RevokedReason, int Version)> _committedRevokeState = new();

    public Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default)
    {
        Tokens.Add(token);
        SnapshotCommittedRevokeState();
        return Task.CompletedTask;
    }

    public Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Task.FromResult(Tokens.FirstOrDefault(t => t.TokenHash == tokenHash));

    public Task<int> RevokeAllForUserAsync(UserId userId, string reason, CancellationToken cancellationToken = default)
    {
        var affected = 0;
        foreach (var token in Tokens.Where(t => t.UserId == userId && !t.IsRevoked))
        {
            token.Revoke(reason, new FakeClock(DateTimeOffset.UtcNow));
            affected++;
        }

        return Task.FromResult(affected);
    }

    /// <summary>TOCTOU-1 (8.12): re-lectura de tokens activos para la verificación post-guardado.</summary>
    public Task<IReadOnlyList<RefreshToken>> GetActiveByUserAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<RefreshToken>>(
            Tokens.Where(t => t.UserId == userId && !t.IsRevoked).ToList());

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveChangesCalls++;
        TokenCountAtLastSave = Tokens.Count;

        if (SaveChangesFailure is not null)
        {
            var failure = SaveChangesFailure;
            if (SaveChangesFailureOnce)
            {
                SaveChangesFailure = null;
            }

            if (RevertPendingRevokeOnConcurrencyFailure)
            {
                RevertPendingRevocations();
                ConcurrencyWinnerAction?.Invoke();
            }

            throw failure;
        }

        SnapshotCommittedRevokeState();
        PostSaveWinnerAction?.Invoke();
        return Task.CompletedTask;
    }

    private void SnapshotCommittedRevokeState()
    {
        _committedRevokeState.Clear();
        foreach (var token in Tokens)
        {
            _committedRevokeState[token.Id] = (token.RevokedAt, token.RevokedReason, token.Version);
        }
    }

    private void RevertPendingRevocations()
    {
        var revokedAt = typeof(RefreshToken).GetProperty(nameof(RefreshToken.RevokedAt))!;
        var revokedReason = typeof(RefreshToken).GetProperty(nameof(RefreshToken.RevokedReason))!;
        var version = typeof(RefreshToken).GetProperty(nameof(RefreshToken.Version))!;

        foreach (var token in Tokens)
        {
            // Un token añadido después del último snapshot (p. ej. por PostSaveWinnerAction,
            // TOCTOU-1) no tiene estado confirmado: su estado actual ES el confirmado.
            if (!_committedRevokeState.TryGetValue(token.Id, out var committed))
            {
                continue;
            }

            revokedAt.SetValue(token, committed.RevokedAt);
            revokedReason.SetValue(token, committed.RevokedReason);
            version.SetValue(token, committed.Version);
        }
    }
}

/// <summary>Publisher que registra las notificaciones publicadas (tarea 8.10, SEC-RES-001).</summary>
public sealed class RecordingPublisher : IPublisher
{
    public List<object> Published { get; } = [];

    public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification
    {
        Published.Add(notification!);
        return Task.CompletedTask;
    }

    public Task Publish(object notification, CancellationToken cancellationToken = default)
        => Publish((INotification)notification, cancellationToken);
}

public sealed class FakeRateLimiter : IRateLimiter
{
    public RateLimitDecision Decision { get; set; } = RateLimitDecision.Allow(9);
    public Exception? Failure { get; set; }
    public int Calls { get; private set; }

    /// <summary>Claves de partición consultadas, en orden (verifica doble partición F-07 y "409 consume cuota").</summary>
    public List<string> Keys { get; } = [];

    public Task<RateLimitDecision> CheckAsync(string partitionKey, int maxRequests, TimeSpan window, CancellationToken cancellationToken = default)
    {
        Calls++;
        Keys.Add(partitionKey);
        if (Failure is not null)
        {
            throw Failure;
        }

        return Task.FromResult(Decision);
    }
}

/// <summary>Guard de cuotas configurable para tests del hook <c>AllowInviteUser</c> (spec 003 §6).</summary>
public sealed class FakeQuotaGuard : IQuotaGuard
{
    public List<Guid> InviteChecks { get; } = [];

    /// <summary>Respuesta de <see cref="AllowInviteUser"/> (defecto: permite, NoOp-compatible).</summary>
    public bool AllowInvites { get; set; } = true;

    public bool AllowCreateTicket(Guid tenantId) => true;

    public bool AllowAddAttachment(Guid tenantId, long bytes) => true;

    public bool AllowInviteUser(Guid tenantId)
    {
        InviteChecks.Add(tenantId);
        return AllowInvites;
    }
}

/// <summary>
/// Rate limiter de pruebas con ventana deslizante REAL por clave (tarea 8.3, CO-001): permite
/// contar intentos por partición exactamente como <c>MemoryRateLimiter</c>, para verificar los
/// límites solo-IP y solo-email del handler de login.
/// </summary>
public sealed class CountingRateLimiter : IRateLimiter
{
    private readonly Dictionary<string, List<DateTimeOffset>> _stamps = [];

    /// <summary>Claves de partición consultadas, en orden (verifica "409 consume cuota" y doble partición).</summary>
    public List<string> Keys { get; } = [];

    public Task<RateLimitDecision> CheckAsync(
        string partitionKey,
        int maxRequests,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        Keys.Add(partitionKey);
        var now = DateTimeOffset.UtcNow;
        var stamps = _stamps.TryGetValue(partitionKey, out var existing)
            ? existing
            : _stamps[partitionKey] = [];

        stamps.RemoveAll(timestamp => timestamp <= now - window);

        if (stamps.Count >= maxRequests)
        {
            return Task.FromResult(RateLimitDecision.Deny(TimeSpan.FromMinutes(1)));
        }

        stamps.Add(now);
        return Task.FromResult(RateLimitDecision.Allow(maxRequests - stamps.Count));
    }
}

/// <summary>Hasher que registra llamadas (tarea 8.3, CO-007): verifica la ruta del hash señuelo.</summary>
public sealed class CountingPasswordHasher : IPasswordHasher
{
    private readonly FakePasswordHasher _inner = new();

    public List<(string Password, string Hash)> VerifyCalls { get; } = [];
    public List<string> HashCalls { get; } = [];

    public string Hash(string password)
    {
        var hash = _inner.Hash(password);
        HashCalls.Add(hash);
        return hash;
    }

    public bool Verify(string password, string hash)
    {
        VerifyCalls.Add((password, hash));
        return _inner.Verify(password, hash);
    }
}

public sealed class FakeJwtTokenGenerator : IJwtTokenGenerator
{
    public AccessToken GenerateAccessToken(UserId userId, Guid tenantId, string tenantSlug, DateTimeOffset issuedAt)
        => new($"access-token-{userId}-{tenantId}-{tenantSlug}", issuedAt.AddMinutes(15));
}

public sealed class FakeMembershipResolver : IMembershipResolver
{
    public MembershipSnapshot? Snapshot { get; set; }

    public FakeMembershipResolver(MembershipSnapshot? snapshot) => Snapshot = snapshot;

    /// <summary>
    /// Replica el contrato del puerto: solo la membership usable (Active/Invited en organización
    /// activa) se resuelve; cualquier otro estado ⇒ <see langword="null"/> (403 NoActiveMembership).
    /// </summary>
    public Task<MembershipSnapshot?> ResolveAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult(IsUsable(Snapshot) ? Snapshot : null);

    private static bool IsUsable(MembershipSnapshot? snapshot) =>
        snapshot is not null
        && snapshot.OrganizationIsActive
        && snapshot.Status is "Active" or "Invited";
}

/// <summary>
/// Snapshot de membership para tests: organización activa con el rol/estado indicados.
/// </summary>
public static class TestMemberships
{
    public static MembershipSnapshot Active(
        Guid tenantId,
        string role = "TenantAdmin",
        string slug = "test-tenant",
        bool passwordChangeRequired = false,
        string status = "Active",
        bool organizationIsActive = true)
        => new(
            Guid.NewGuid(),
            tenantId,
            slug,
            role,
            status,
            passwordChangeRequired,
            organizationIsActive);
}

/// <summary>
/// Repositorio en memoria de <c>Organization</c>. Registra cuántas veces se pidió guardar (H3) y
/// permite simular la pérdida de una carrera de unicidad mediante excepciones tipadas del puerto.
/// </summary>
public sealed class InMemoryOrganizationRepository(params Organization[] organizations) : IOrganizationRepository
{
    private readonly List<Organization> _organizations = [.. organizations];

    /// <summary>Número de invocaciones a <see cref="SaveChangesAsync"/> (boundary H3).</summary>
    public int SaveChangesCalls { get; private set; }

    /// <summary>
    /// Excepción tipada que lanza <see cref="SaveChangesAsync"/> al invocarse (simula la violación
    /// del índice único traducida por la implementación EF, H13/F-01).
    /// </summary>
    public Exception? SaveChangesFailure { get; set; }

    public Task<Organization?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
        => Task.FromResult(_organizations.FirstOrDefault(o => o.Slug.Value == slug));

    public Task<Organization?> GetByIdAsync(OrganizationId organizationId, CancellationToken cancellationToken = default)
        => Task.FromResult(_organizations.FirstOrDefault(o => o.Id == organizationId));

    public Task<Organization?> GetByIdIncludingMembershipsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(_organizations.FirstOrDefault(o => o.Id == organizationId));

    public Task AddAsync(Organization organization, CancellationToken cancellationToken = default)
    {
        _organizations.Add(organization);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveChangesCalls++;
        if (SaveChangesFailure is not null)
        {
            throw SaveChangesFailure;
        }

        return Task.CompletedTask;
    }

    /// <summary>Listado en memoria con los mismos filtros que el repo EF (spec 003, US-5).</summary>
    public Task<IReadOnlyList<UserDirectoryEntry>> ListMembersAsync(
        OrganizationId organizationId,
        MembershipStatus? status,
        Role? role,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var entries = _organizations
            .SelectMany(organization => organization.Memberships)
            .Where(membership => membership.OrganizationId == organizationId)
            .Select(membership => new UserDirectoryEntry(
                membership.UserId.Value,
                membership.Id.Value,
                string.Empty, // el email lo aporta Users; los tests de listado pasan por Api real
                membership.Role.Value,
                membership.Status.Value,
                membership.CreatedAt,
                membership.ActivatedAt));

        if (status is { } statusFilter)
        {
            entries = entries.Where(entry => entry.Status == statusFilter.Value);
        }

        if (role is { } roleFilter)
        {
            entries = entries.Where(entry => entry.Role == roleFilter.Value);
        }

        var list = entries
            .OrderBy(entry => entry.MembershipId)
            .Skip(offset)
            .Take(limit)
            .ToList();

        return Task.FromResult<IReadOnlyList<UserDirectoryEntry>>(list);
    }

    public Task<int> CountMembersAsync(
        OrganizationId organizationId,
        MembershipStatus? status,
        Role? role,
        CancellationToken cancellationToken = default)
    {
        var count = _organizations
            .SelectMany(organization => organization.Memberships)
            .Count(membership => membership.OrganizationId == organizationId
                && (status is null || membership.Status == status)
                && (role is null || membership.Role == role));

        return Task.FromResult(count);
    }
}

/// <summary>Resolver de permisos configurable: concede o deniega y registra las consultas.</summary>
public sealed class FakeMembershipPermissionsResolver(bool granted = true) : IMembershipPermissionsResolver
{
    public List<(Guid UserId, Guid TenantId, string Permission)> Queries { get; } = [];

    public Task<MembershipSnapshot?> ResolveSnapshotAsync(
        UserId userId,
        Guid tenantId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<MembershipSnapshot?>(granted ? TestMemberships.Active(tenantId) : null);

    public Task<bool> HasPermissionAsync(
        UserId userId,
        Guid tenantId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        Queries.Add((userId.Value, tenantId, permission));
        return Task.FromResult(granted);
    }
}


public sealed class RecordingAuditLogger : IAuditLogger
{
    public List<AuditLogEntry> Entries { get; } = [];

    public Task LogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

public static class TestUsers
{
    public static User CreateUser(
        string email = "user@fixedfy.test",
        string password = "Secret123!",
        FakeClock? clock = null)
    {
        clock ??= new FakeClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

        // Spec 003, ola 2 (H4/D4): el usuario NO lleva tenant; la membership lo aporta.
        return User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(new FakePasswordHasher().Hash(password)),
            clock).Value;
    }

    public static RefreshToken CreateToken(
        User user,
        string secret,
        Guid tenantId,
        FakeClock clock,
        string? previousHash = null,
        TimeSpan? lifetime = null)
        => RefreshToken.Create(
            user.Id,
            tenantId,
            RefreshTokenSecret.Hash(secret),
            previousHash,
            clock.UtcNow.Add(lifetime ?? TimeSpan.FromDays(7)),
            clock);
}

/// <summary>Fábrica de agregados de tenancy para tests (spec 003): raíz + miembros vía la raíz.</summary>
public static class TestTenancy
{
    public static readonly FakeClock Clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    /// <summary>
    /// Organización activa con su <c>TenantAdmin</c> fundador activo (el usuario queda con
    /// <c>TenantId</c> coherente, como el caso de uso de provisioning). Devuelve también el admin
    /// para usarlo como actor de las mutaciones de gestión.
    /// </summary>
    public static (Organization Organization, User Admin) CreateOrganization(
        string slug = "acme",
        string adminEmail = "admin@acme.test")
    {
        // Ola 2 (H4/D4): el usuario no lleva tenant; la membership (creada por la raíz) es la
        // única fuente del tenant.
        var admin = TestUsers.CreateUser(adminEmail, clock: Clock);
        var organization = Organization.Provision("Acme Soporte", slug, admin.Id, Clock).Value;
        return (organization, admin);
    }

    /// <summary>Añade un miembro a la organización vía la raíz (Invited o Active).</summary>
    public static Membership AddMember(
        Organization organization,
        string email,
        string role = "Agent",
        MembershipStatus? status = null,
        bool passwordChangeRequired = false)
    {
        var member = TestUsers.CreateUser(email, clock: Clock);
        var result = organization.AddMembership(
            member.Id,
            Role.Create(role).Value,
            status ?? MembershipStatus.Active,
            passwordChangeRequired,
            Clock);
        Assert.True(result.IsSuccess, result.Error.Description);
        return organization.Memberships.Single(m => m.UserId == member.Id);
    }

    /// <summary>Carga el miembro de la organización por id de usuario.</summary>
    public static Membership GetMember(Organization organization, Guid userId) =>
        organization.Memberships.Single(m => m.UserId.Value == userId);

    /// <summary>
    /// Snapshot fiel al estado REAL del agregado (el <c>MembershipId</c> coincide con la fila,
    /// requisito del caso de uso de primer cambio de contraseña).
    /// </summary>
    public static MembershipSnapshot SnapshotOf(Organization organization, Membership membership) =>
        new(
            membership.Id.Value,
            organization.Id.Value,
            organization.Slug.Value,
            membership.Role.Value,
            membership.Status.Value,
            membership.PasswordChangeRequired,
            organization.IsActive);
}
