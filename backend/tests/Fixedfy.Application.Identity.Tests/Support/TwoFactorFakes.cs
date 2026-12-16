using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Tests.Support;

/// <summary>
/// Fakes de los puertos nuevos de la spec 004 (BE-02/T3). Los de 002/003 siguen en
/// <see cref="Fakes"/>; estos viven en fichero propio para no inflar el compartido.
/// </summary>

/// <summary>Protector AES-GCM simulado: prefijo no ambiguo, round-trip real entre Protect/Unprotect.</summary>
public sealed class FakeSecretProtector : ISecretProtector
{
    public const string Prefix = "ENC:";

    public List<string> Protected { get; } = [];
    public List<string> Unprotected { get; } = [];

    public string Protect(string plaintext)
    {
        Protected.Add(plaintext);
        return Prefix + plaintext;
    }

    public string Unprotect(string cipher)
    {
        if (cipher.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var plaintext = cipher[Prefix.Length..];
            Unprotected.Add(plaintext);
            return plaintext;
        }

        throw new FormatException("Cifra corrupta (fake): el puerto falla explícito.");
    }
}

/// <summary>Verificador TOTP simulado: válido solo para el par secreto/código configurado.</summary>
public sealed class FakeTotpVerifier : ITotpVerifier
{
    public string? ValidSecret { get; set; }
    public string? ValidCode { get; set; }

    public bool Verify(string base32Secret, string code, DateTimeOffset now) =>
        string.Equals(base32Secret, ValidSecret, StringComparison.Ordinal)
        && string.Equals(code, ValidCode, StringComparison.Ordinal);
}

/// <summary>Generador de secreto Base32 simulado (160 bits de muestra, 32 caracteres).</summary>
public sealed class FakeTotpSecretGenerator : ITotpSecretGenerator
{
    public int Calls { get; private set; }
    public string Next { get; set; } = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";

    public string GenerateBase32Secret()
    {
        Calls++;
        return Next;
    }
}

/// <summary>
/// Generador de códigos de recuperación simulado: formato <c>xxxxx-xxxxx</c> secuencial y hashes
/// MAC prefijados; <see cref="Hash"/> devuelve el hash correspondiente (misma normalización fake).
/// </summary>
public sealed class FakeRecoveryCodeGenerator : IRecoveryCodeGenerator
{
    private int _counter;

    public int LastCount { get; private set; }
    public List<RecoveryCodeBlock> Blocks { get; } = [];

    public RecoveryCodeBlock Generate(int count)
    {
        LastCount = count;
        var codes = new List<string>(count);
        var hashes = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            _counter++;
            var code = $"AAAAA-{_counter:D5}";
            codes.Add(code);
            hashes.Add(Hash(code));
        }

        var block = new RecoveryCodeBlock(codes, hashes);
        Blocks.Add(block);
        return block;
    }

    public string Hash(string plaintextCode) => "MAC:" + plaintextCode;
}

/// <summary>Generador de challenge simulado: tokens largos (≥128 bits de muestra) secuenciales.</summary>
public sealed class FakeChallengeTokenGenerator : IChallengeTokenGenerator
{
    private int _counter;

    public int Calls { get; private set; }
    public List<string> Tokens { get; } = [];

    public string CreateToken()
    {
        Calls++;
        _counter++;
        var token = $"challenge-token-{_counter}-0123456789abcdef0123456789abcdef";
        Tokens.Add(token);
        return token;
    }
}

/// <summary>Contexto de petición simulado (S-02): IP/UA configurables.</summary>
public sealed class FakeIpContext(string? ip = null, string? ua = null) : IIpContext
{
    public AuditRequestContext Snapshot { get; set; } = new(ip, ua);
}

/// <summary>Lector del trail de auditoría simulado (H-16): entradas configurables por test.</summary>
public sealed class InMemoryAuditLogReader : IAuditLogReader
{
    public List<AuditTrailEntry> Entries { get; } = [];

    /// <summary>Resolución alternativa (p. ej. filtrar por actor para probar la auto-contención).</summary>
    public Func<Guid, IReadOnlyList<AuditTrailEntry>>? Resolver { get; set; }

    public Task<IReadOnlyList<AuditTrailEntry>> GetByActorAsync(
        Guid actorId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Resolver is not null ? Resolver(actorId) : (IReadOnlyList<AuditTrailEntry>)Entries);
}

/// <summary>
/// Almacén de retención simulado (puerto <c>IRetentionCandidateStore</c>). Los estados de
/// membership se DERIVAN de las organizaciones cargadas (consistencia garantizada); con
/// <see cref="StatesOverride"/> un test puede simular la reactivación entre selección y
/// re-lectura (S-03) sin tocar los agregados.
/// </summary>
public sealed class FakeRetentionStore : IRetentionCandidateStore
{
    public List<Guid> Candidates { get; set; } = [];
    public Dictionary<Guid, Organization> Organizations { get; } = [];

    /// <summary>Estados que PREVALECEN sobre la derivación desde las organizaciones (S-03).</summary>
    public Dictionary<Guid, IReadOnlyList<UserMembershipState>>? StatesOverride { get; set; }

    public List<DateTimeOffset> CandidateCutoffs { get; } = [];
    public int GetCandidatesCalls { get; private set; }
    public int GetStatesCalls { get; private set; }
    public int OrganizationLoads { get; private set; }

    public Task<IReadOnlyList<RetentionCandidate>> GetCandidatesAsync(
        DateTimeOffset deactivatedOnOrBeforeUtc,
        CancellationToken cancellationToken = default)
    {
        GetCandidatesCalls++;
        CandidateCutoffs.Add(deactivatedOnOrBeforeUtc);
        IReadOnlyList<RetentionCandidate> result = [.. Candidates.Select(id => new RetentionCandidate(id))];
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<UserMembershipState>> GetMembershipStatesAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        GetStatesCalls++;
        if (StatesOverride is { } overrides && overrides.TryGetValue(userId, out var overridden))
        {
            return Task.FromResult(overridden);
        }

        IReadOnlyList<UserMembershipState> states = [.. Organizations.Values
            .SelectMany(organization => organization.Memberships
                .Where(membership => membership.UserId.Value == userId)
                .Select(membership => new UserMembershipState(
                    membership.Id.Value,
                    organization.Id.Value,
                    organization.Name,
                    membership.Role.Value,
                    membership.Status.Value,
                    organization.IsActive,
                    membership.CreatedAt,
                    membership.ActivatedAt,
                    membership.DeactivatedAt)))];

        return Task.FromResult(states);
    }

    public Task<Organization?> GetOrganizationForSystemMutationsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default)
    {
        OrganizationLoads++;
        return Task.FromResult(Organizations.TryGetValue(organizationId.Value, out var organization)
            ? organization
            : null);
    }
}

/// <summary>
/// Almacén de refresh con METADATOS de sesión para el export (H-16): sobrescribe el DIM que por
/// defecto lanza <see cref="NotSupportedException"/>.
/// </summary>
public sealed class SessionMetadataRefreshTokenStore : IRefreshTokenStore
{
    public List<RefreshToken> Tokens { get; } = [];

    public Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default)
    {
        Tokens.Add(token);
        return Task.CompletedTask;
    }

    public Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Task.FromResult(Tokens.FirstOrDefault(token => token.TokenHash == tokenHash));

    public Task<int> RevokeAllForUserAsync(UserId userId, string reason, CancellationToken cancellationToken = default)
    {
        var affected = 0;
        foreach (var token in Tokens.Where(token => token.UserId == userId && !token.IsRevoked))
        {
            token.Revoke(reason, new FakeClock(DateTimeOffset.UtcNow));
            affected++;
        }

        return Task.FromResult(affected);
    }

    public Task<IReadOnlyList<RefreshToken>> GetActiveByUserAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<RefreshToken>>(
            Tokens.Where(token => token.UserId == userId && !token.IsRevoked).ToList());

    public Task<IReadOnlyList<RefreshTokenSessionMetadata>> GetSessionMetadataByUserAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<RefreshTokenSessionMetadata>>(
            [.. Tokens.Where(token => token.UserId == userId)
                .Select(token => new RefreshTokenSessionMetadata(token.CreatedAt, token.ExpiresAt, token.RevokedAt))]);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Repositorio de usuarios CON estado 2FA: implementa los dos DIM nuevos de
/// <c>IUserRepository</c> (hidratación con colecciones y lookup por hash de challenge) y permite
/// simular la pérdida de una carrera de guardado (<c>UserConcurrencyException</c>, H-06/S-05).
/// </summary>
public sealed class TwoFactorUserRepository(params User[] users) : IUserRepository
{
    private readonly List<User> _users = [.. users];

    public int SaveChangesCalls { get; private set; }

    /// <summary>Excepción que lanza <see cref="SaveChangesAsync"/> (carrera perdida, H-06/S-05).</summary>
    public Exception? SaveChangesFailure { get; set; }

    /// <summary>Si es <c>true</c>, el fallo ocurre UNA sola vez y el siguiente guardado tiene éxito (reintento H-06).</summary>
    public bool SaveChangesFailureOnce { get; set; }

    public Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(user => user.Email.Value == normalizedEmail));

    public Task<User?> GetByIdAsync(UserId userId, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(user => user.Id == userId));

    public Task<User?> GetByIdWithTwoFactorStateAsync(UserId userId, CancellationToken cancellationToken = default)
        => GetByIdAsync(userId, cancellationToken); // En memoria las colecciones ya están en el agregado.

    public Task<User?> FindByChallengeTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Task.FromResult(_users.FirstOrDefault(user =>
            user.ActiveTwoFactorChallenge is { } challenge
            && string.Equals(challenge.TokenHash, tokenHash, StringComparison.Ordinal)));

    public Task AddAsync(User user, CancellationToken cancellationToken = default)
    {
        _users.Add(user);
        return Task.CompletedTask;
    }

    /// <summary>Variante síncrona para tests que construyen el repositorio antes del handler.</summary>
    public void Add(User user) => _users.Add(user);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveChangesCalls++;
        if (SaveChangesFailure is not null)
        {
            var failure = SaveChangesFailure;
            if (SaveChangesFailureOnce)
            {
                SaveChangesFailure = null;
            }

            throw failure;
        }

        return Task.CompletedTask;
    }
}

/// <summary>Helpers de estado 2FA para las suites de 004 (mismo patrón que <see cref="TestUsers"/>).</summary>
public static class TwoFactorTestSetup
{
    public static User CreateUser(FakeClock clock, string email = "user@fixedfy.test") =>
        TestUsers.CreateUser(email: email, clock: clock);

    /// <summary>Deja el usuario con un enrolamiento PENDIENTE (secreto cifrado, no habilitado).</summary>
    public static void StartEnrollment(User user, FakeClock clock, string cipher = "ENC:BASE32SECRET") =>
        Assert.True(
            user.BeginTwoFactorEnrollment(TwoFactorSecret.Create(cipher).Value, clock).IsSuccess);

    /// <summary>Deja el usuario con 2FA HABILITADO (+ bloque de códigos de recuperación).</summary>
    public static void EnableTwoFactor(
        User user,
        FakeClock clock,
        IReadOnlyList<string>? hashes = null,
        string cipher = "ENC:BASE32SECRET")
    {
        StartEnrollment(user, clock, cipher);
        Assert.True(user.ConfirmTwoFactor(clock).IsSuccess);
        Assert.True(user.ReplaceRecoveryCodes(hashes ?? ["MAC:code-1", "MAC:code-2"], clock).IsSuccess);
    }

    /// <summary>Emite un challenge activo con el hash del token (patrón del login).</summary>
    public static TwoFactorChallenge IssueChallenge(User user, string token, FakeClock clock, TimeSpan? ttl = null)
    {
        var issue = user.IssueTwoFactorChallenge(
            ChallengeTokenHasher.Hash(token), ttl ?? TimeSpan.FromMinutes(5), clock);
        Assert.True(issue.IsSuccess, issue.Error.Description);
        return user.ActiveTwoFactorChallenge!;
    }
}
