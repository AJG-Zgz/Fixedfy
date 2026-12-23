using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Events;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

public sealed class User : AggregateRoot<UserId>
{
    public Email Email { get; private set; } = null!;
    public PasswordHash PasswordHash { get; private set; } = null!;
    // Spec 003, ola 2 (H4/D4/F-02): el campo `TenantId` ha sido RETIRADO. El tenant activo y el
    // rol viven EXCLUSIVAMENTE en `Membership{UserId, OrganizationId, Role, Status}`; cualquier
    // lectura de tenant sale de `IMembershipResolver` (snapshot de membership). El
    // `RefreshToken.TenantId` se conserva: es un DATO del token, no de identidad.
    public bool IsActive { get; private set; } = true;
    public int AccessFailedCount { get; private set; }
    public DateTimeOffset? LockoutEnd { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }

    // ------------------------------------------------------------------ Spec 004: estado 2FA (§3)

    /// <summary>Cifra opaca del secreto TOTP (D5): Domain solo la guarda; nunca descifra ni verifica.</summary>
    public TwoFactorSecret? TwoFactorSecret { get; private set; }

    public bool TwoFactorEnabled { get; private set; }
    public DateTimeOffset? TwoFactorConfirmedAt { get; private set; }

    /// <summary>
    /// Marcador de anonimización irreversible (US-7/US-8). No se usa <c>IsActive=false</c> como
    /// señal de cuenta borrada porque el job de retención anonimiza usuarios YA inactivos
    /// (H-07) y la idempotencia exige distinguir «desactivado» de «anonimizado».
    /// <b>Para T2/DB-01</b>: columna aditiva (p. ej. <c>Users.IsAnonymized</c>, default <c>false</c>).
    /// </summary>
    public bool IsAnonymized { get; private set; }

    // ------------------------------------------------------------------ Spec 009 (D5): idioma preferido

    /// <summary>
    /// Idioma preferido del usuario para las notificaciones (spec 009, §3 US-3/§7 y D5 — toque
    /// mínimo en Identity autorizado). El <c>EmailNotificationDeliveryRunner</c> lo lee tras el
    /// JOIN para elegir la plantilla i18n del email. Nace <see cref="PreferredLanguageDefault"/>
    /// («es»); solo acepta valores de <see cref="AllowedPreferredLanguages"/> (invariante de
    /// Domain — el PATCH del perfil lo re-valida FluentValidation como forma → 400).
    /// </summary>
    public string PreferredLanguage { get; private set; } = PreferredLanguageDefault;

    /// <summary>Idioma por defecto (AGENTS §8: ES default; las plantillas embebidas cubren es/en).</summary>
    public const string PreferredLanguageDefault = "es";

    /// <summary>Cota de longitud de la columna <c>Users.PreferredLanguage</c> (los valores válidos
    /// miden 2; la cota deja margen para valores futuros de dos letras con variante regional).</summary>
    public const int PreferredLanguageMaxLength = 8;

    /// <summary>Allowlist cerrada de idiomas con plantilla (AGENTS §8: ES+EN obligatorios).</summary>
    public static readonly IReadOnlyList<string> AllowedPreferredLanguages = ["es", "en"];

    private readonly List<TwoFactorChallenge> _twoFactorChallenges = [];
    private readonly List<RecoveryCode> _recoveryCodes = [];

    /// <summary>
    /// Exposición de solo lectura: las hijas se mutan SOLO vía esta raíz (mismo patrón que
    /// <c>Organization</c> con <c>Membership</c>). T2 las mapea con carga selectiva y
    /// delete-orphan para no hidratarlas en cada login (riesgo ARCH-01 §4.2).
    /// </summary>
    public IReadOnlyCollection<TwoFactorChallenge> TwoFactorChallenges => _twoFactorChallenges.AsReadOnly();
    public IReadOnlyCollection<RecoveryCode> RecoveryCodes => _recoveryCodes.AsReadOnly();

    /// <summary>
    /// El challenge activo (máx. 1 por usuario). El hash, la expiración y el estado de bloqueo
    /// los EVALÚA Application (D6): Domain solo expone el estado.
    /// </summary>
    public TwoFactorChallenge? ActiveTwoFactorChallenge => _twoFactorChallenges.FirstOrDefault();

    /// <summary>Códigos de recuperación aún sin consumir (export US-6: <c>recoveryCodesRemaining</c>).</summary>
    public int RemainingRecoveryCodes => _recoveryCodes.Count(code => !code.IsUsed);

    private User() { } // EF Core

    private User(UserId id, Email email, PasswordHash passwordHash, IDateTimeProvider clock)
        : base(id)
    {
        Email = email;
        PasswordHash = passwordHash;
        CreatedAt = clock.UtcNow;
    }

    public static Result<User> Create(Email email, PasswordHash passwordHash, IDateTimeProvider clock)
    {
        if (email.Value.Contains('@') == false)
            return Result.Failure<User>(new Error("User.InvalidEmail", "Email is invalid"));

        if (string.IsNullOrEmpty(passwordHash.Value))
            return Result.Failure<User>(new Error("User.EmptyPasswordHash", "Password hash cannot be empty"));

        return Result.Success(new User(UserId.Create(), email, passwordHash, clock));
    }

    public Result RecordLoginSuccess(IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (!IsActive)
            return Result.Failure(new Error("User.Inactive", "User account is inactive"));

        if (IsLockedOut(clock))
            return Result.Failure(new Error("User.LockedOut", $"Account is locked until {LockoutEnd:O}"));

        AccessFailedCount = 0;
        LockoutEnd = null;
        LastLoginAt = clock.UtcNow;

        // H7 (spec 003, design §2.10): el tenant del evento lo aporta Application desde la
        // membership resuelta (D4/F-02); sin parámetro queda Guid.Empty (cero como marcador de
        // evento sin tenant, no una lectura de identidad).
        AddDomainEvent(new UserLoggedIn(Id, tenantId ?? Guid.Empty, "system", "system", clock.UtcNow));
        return Result.Success();
    }

    public Result RecordLoginFailure(int maxAttempts, TimeSpan lockoutWindow, IDateTimeProvider clock, Guid? tenantId = null)
    {
        AccessFailedCount++;

        if (AccessFailedCount >= maxAttempts)
        {
            LockoutEnd = clock.UtcNow.Add(lockoutWindow);
            // H7: tenant derivado de la membership resuelta por Application (nunca de identidad).
            AddDomainEvent(new AccountLocked(Id, tenantId ?? Guid.Empty, LockoutEnd.Value, clock.UtcNow));
        }

        AddDomainEvent(new LoginFailed(Email.Value, "system", "system", "InvalidCredentials", clock.UtcNow));
        return Result.Success();
    }

    public bool IsLockedOut(IDateTimeProvider clock) => LockoutEnd.HasValue && LockoutEnd.Value > clock.UtcNow;

    public void UnlockIfExpired(IDateTimeProvider clock)
    {
        if (LockoutEnd.HasValue && LockoutEnd.Value <= clock.UtcNow)
        {
            LockoutEnd = null;
            AccessFailedCount = 0;
        }
    }

    // Spec 003, ola 2: `SetTenantId` RETIRADO con la columna (D4/H4). El tenant vive en
    // `Membership`; ningún agregado de identidad lleva tenant.

    /// <summary>
    /// Sustituye el hash de contraseña (spec 003, US-6: primer cambio obligatorio; la nueva
    /// contraseña ya fue validada con el VO <c>Password</c> y hasheada con Argon2id por
    /// Application). Lo invoca el caso de uso a través del agregado; nunca se persiste la
    /// contraseña en claro.
    /// </summary>
    public Result ChangePassword(PasswordHash newPassword)
    {
        if (string.IsNullOrEmpty(newPassword.Value))
            return Result.Failure(new Error("User.EmptyPasswordHash", "Password hash cannot be empty"));

        PasswordHash = newPassword;
        return Result.Success();
    }

    public void Deactivate() => IsActive = false;

    // ------------------------------------------------------------------ Spec 009 (D5): perfil propio

    /// <summary>
    /// Actualiza el idioma preferido del PROPIO usuario (spec 009, PATCH de perfil D5): normaliza
    /// (trim + minúsculas, comparación ORDINAL) y valida contra <see cref="AllowedPreferredLanguages"/>
    /// — cualquier otro valor (o vacío) rechaza con <c>User.InvalidPreferredLanguage</c>: el
    /// idioma alimenta la selección de plantilla i18n del email y jamás puede dejar al usuario
    /// sin plantilla (la allowlist es la MISMA del renderer de Infrastructure).
    /// </summary>
    public Result UpdatePreferredLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Result.Failure(InvalidPreferredLanguage());
        }

        var normalized = language.Trim().ToLowerInvariant();
        if (!AllowedPreferredLanguages.Contains(normalized, StringComparer.Ordinal))
        {
            return Result.Failure(InvalidPreferredLanguage());
        }

        PreferredLanguage = normalized;
        return Result.Success();
    }

    private static Error InvalidPreferredLanguage() =>
        new("User.InvalidPreferredLanguage", "The preferred language must be 'es' or 'en'");

    // ------------------------------------------------------------------ Spec 004: 2FA (US-1, US-2, US-4, US-5)

    /// <summary>
    /// Inicia el enrolamiento de 2FA (US-1): guarda la cifra opaca (Application ya cifró el
    /// secreto Base32 vía <c>ISecretProtector</c>) en estado «pendiente» (no habilitado).
    /// Rechaza si el 2FA ya está habilitado (US-1: debe desactivarlo primero) y SOBRESCRIBE un
    /// enrolamiento pendiente anterior (regla §6-1: como máximo un enrolamiento pendiente).
    /// El tenant del evento lo aporta Application (H7).
    /// </summary>
    public Result BeginTwoFactorEnrollment(TwoFactorSecret? encryptedSecret, IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (TwoFactorEnabled)
            return Result.Failure(new Error("User.TwoFactorAlreadyEnabled", "Two-factor authentication is already enabled"));

        if (encryptedSecret is null || string.IsNullOrEmpty(encryptedSecret.Value))
            return Result.Failure(new Error("User.EmptyTwoFactorSecret", "The encrypted two-factor secret cannot be empty"));

        TwoFactorSecret = encryptedSecret;
        TwoFactorConfirmedAt = null;

        AddDomainEvent(new TwoFactorEnrollmentStarted(Id, tenantId ?? Guid.Empty, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>
    /// Activa el 2FA (US-1, paso «activate»): exige un enrolamiento pendiente (Application ya
    /// verificó el código TOTP contra el secreto pendiente vía <c>ITotpVerifier</c>; esa
    /// verificación NO vive en Domain, D6). Tras confirmar, Application registra el bloque de
    /// códigos de recuperación con <see cref="ReplaceRecoveryCodes"/> (regla §6-2: al activar
    /// existe ≥1 código vigente). El reloj entra por <c>IDateTimeProvider</c>.
    /// </summary>
    public Result ConfirmTwoFactor(IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (TwoFactorEnabled || TwoFactorSecret is null)
            return Result.Failure(new Error("User.TwoFactorNotPending", "There is no pending two-factor enrollment"));

        TwoFactorEnabled = true;
        TwoFactorConfirmedAt = clock.UtcNow;

        AddDomainEvent(new TwoFactorActivated(Id, tenantId ?? Guid.Empty, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>
    /// Desactiva el 2FA (US-4/US-5): borra secreto, códigos de recuperación y challenges
    /// pendientes (regla §6-2). H-11: la REGLA de obligatoriedad vive aquí —
    /// <paramref name="tenantAdminEnforcementActive"/> lo decide Application con datos de BD
    /// (rol/admin activo) y el flag de entorno solo alimenta ese cálculo; con <c>true</c>
    /// (TenantAdmin) se rechaza con <c>User.TwoFactorMandatory</c> (su único camino es seguir
    /// teniéndolo). Rechaza también si no había 2FA habilitado.
    /// </summary>
    public Result DisableTwoFactor(bool tenantAdminEnforcementActive, IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (!TwoFactorEnabled)
            return Result.Failure(new Error("User.TwoFactorNotEnabled", "Two-factor authentication is not enabled"));

        if (tenantAdminEnforcementActive)
            return Result.Failure(new Error("User.TwoFactorMandatory", "Two-factor authentication cannot be disabled for tenant administrators"));

        ClearTwoFactorState();

        AddDomainEvent(new TwoFactorDisabled(Id, tenantId ?? Guid.Empty, clock.UtcNow));
        return Result.Success();
    }

    // ------------------------------------------------------------------ Spec 004: challenge de login (US-2)

    /// <summary>
    /// Emite el challenge de login (US-2): Application generó el token opaco (≥128 bits,
    /// S-07) y pasa SOLO su hash. Regla §6-1: máximo UN challenge activo — uno nuevo
    /// reemplaza al anterior (un login nuevo invalida el challenge previo). El TTL (5 min en
    /// MVP) lo decide Application. Rechaza si el usuario no tiene 2FA habilitado.
    /// La expiración del challenge activo la evalúa Application vía
    /// <see cref="TwoFactorChallenge.IsExpired"/> (D6).
    /// </summary>
    public Result IssueTwoFactorChallenge(string tokenHash, TimeSpan ttl, IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (!TwoFactorEnabled)
            return Result.Failure(new Error("User.TwoFactorNotEnabled", "Two-factor authentication is not enabled"));

        if (ttl <= TimeSpan.Zero)
            return Result.Failure(new Error("User.InvalidChallengeTtl", "The challenge TTL must be positive"));

        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new ArgumentException("Token hash is required", nameof(tokenHash));

        // Reemplazo (regla §6-1): la colección contiene 0..1 challenge; el anterior sale (EF
        // delete-orphan lo elimina; configuración en T2/DB-01).
        _twoFactorChallenges.Clear();
        _twoFactorChallenges.Add(TwoFactorChallenge.Create(Id, tokenHash, ttl, clock));

        // La auditoría `TwoFactorChallengeIssued` (H-05) la registra Application, no Domain.
        return Result.Success();
    }

    /// <summary>
    /// Registra un fallo de verificación del challenge activo (US-2). Al quinto fallo el
    /// challenge queda <see cref="TwoFactorChallenge.IsLocked"/> (inutilizable: no se puede
    /// consumir; Application responde <c>403 TwoFactorLocked</c>). El incremento ATÓMICO ante
    /// dos verify paralelos lo garantiza T2/DB-01 con token de concurrencia en la fila
    /// (ARCH-01/H-06, S-05): si la carrera atraviesa este método dos veces, un solo
    /// <c>SaveChanges</c> persiste y el otro falla con <c>DbUpdateConcurrencyException</c>.
    /// </summary>
    public Result RecordTwoFactorChallengeFailure(IDateTimeProvider clock, Guid? tenantId = null)
    {
        var challenge = ActiveTwoFactorChallenge;
        if (challenge is null)
            return Result.Failure(new Error("User.TwoFactorChallengeNotFound", "There is no active two-factor challenge"));

        if (challenge.IsLocked)
            return Result.Failure(new Error("User.TwoFactorLocked", "The two-factor challenge is locked after too many failed attempts"));

        challenge.RecordFailure();

        AddDomainEvent(new TwoFactorChallengeFailed(Id, tenantId ?? Guid.Empty, challenge.FailedCount, challenge.IsLocked, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>
    /// Consume el challenge activo (verify con código TOTP correcto). No puede consumirse un
    /// challenge bloqueado (S-05/regla §3); la expiración la evalúa Application ANTES de
    /// invocar (D6). El challenge consumido sale de la colección (delete-orphan en T2).
    /// </summary>
    public Result ConsumeTwoFactorChallenge(IDateTimeProvider clock, Guid? tenantId = null)
    {
        var challenge = ActiveTwoFactorChallenge;
        if (challenge is null)
            return Result.Failure(new Error("User.TwoFactorChallengeNotFound", "There is no active two-factor challenge"));

        if (challenge.IsLocked)
            return Result.Failure(new Error("User.TwoFactorLocked", "The two-factor challenge is locked after too many failed attempts"));

        _twoFactorChallenges.Clear();
        return Result.Success();
    }

    // ------------------------------------------------------------------ Spec 004: códigos de recuperación (US-1, US-2, US-4)

    /// <summary>
    /// Sustituye el bloque de códigos de recuperación (activación US-1 y regeneración US-4):
    /// en bloque, el conjunto anterior queda inválido (regla §6-4). Domain NO impone la cifra
    /// exacta (10 en MVP) pero SÍ el invariante de la regla §6-2: debe quedar ≥1 código
    /// vigente; además rechaza hashes vacíos o duplicados. Exige 2FA habilitado. Los hashes
    /// (HMAC-SHA256) los calcula Application/Infrastructure; Domain no ve códigos en claro.
    /// </summary>
    public Result ReplaceRecoveryCodes(IEnumerable<string>? hashes, IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (!TwoFactorEnabled)
            return Result.Failure(new Error("User.TwoFactorNotEnabled", "Two-factor authentication is not enabled"));

        var hashList = hashes?.ToList() ?? [];

        if (hashList.Count == 0)
            return Result.Failure(new Error("User.NoRecoveryCodes", "At least one recovery code is required"));

        if (hashList.Any(hash => string.IsNullOrWhiteSpace(hash)))
            return Result.Failure(new Error("User.EmptyRecoveryCodeHash", "Recovery code hashes cannot be empty"));

        if (hashList.Distinct(StringComparer.Ordinal).Count() != hashList.Count)
            return Result.Failure(new Error("User.DuplicateRecoveryCodeHash", "Recovery code hashes must be unique"));

        _recoveryCodes.Clear();
        foreach (var hash in hashList)
            _recoveryCodes.Add(RecoveryCode.Create(Id, hash, clock));

        AddDomainEvent(new RecoveryCodesRegenerated(Id, tenantId ?? Guid.Empty, hashList.Count, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>
    /// Consume un código de recuperación (US-2: login sin dispositivo): solo códigos del propio
    /// usuario, no usados y dentro del bloque vigente; un solo uso (regla §6-4). El error es
    /// SIEMPRE <c>User.InvalidRecoveryCode</c> (no existe / ya usado / hash vacío) sin
    /// oráculo. <b>S-05</b>: la atomicidad de la carrera la da T2/DB-01 con el concurrency
    /// token (ver comentario de <see cref="RecoveryCode"/>); el Domain marca
    /// <c>UsedAt=now</c> y emite <c>RecoveryCodeUsed</c>.
    /// </summary>
    public Result ConsumeRecoveryCode(string? hash, IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (!TwoFactorEnabled)
            return Result.Failure(new Error("User.TwoFactorNotEnabled", "Two-factor authentication is not enabled"));

        if (string.IsNullOrWhiteSpace(hash))
            return Result.Failure(new Error("User.InvalidRecoveryCode", "The recovery code is invalid"));

        var code = _recoveryCodes.FirstOrDefault(candidate =>
            !candidate.IsUsed && string.Equals(candidate.Hash, hash, StringComparison.Ordinal));

        if (code is null)
            return Result.Failure(new Error("User.InvalidRecoveryCode", "The recovery code is invalid"));

        code.MarkUsed(clock.UtcNow);

        AddDomainEvent(new RecoveryCodeUsed(Id, tenantId ?? Guid.Empty, clock.UtcNow));
        return Result.Success();
    }

    // ------------------------------------------------------------------ Spec 004: privacidad RGPD (US-7, US-8)

    /// <summary>
    /// Anonimización en sitio (US-7 D3, US-8 retención H-07/H-09): sustituye el email por un
    /// placeholder (construido con el VO <see cref="Email"/>; el formato canónico del flujo es
    /// <c>deleted-{userId:N}@anonymized.invalid</c>, que cumple la regex del VO — fijado por
    /// test), el hash por un señuelo inservible (Application lo fabricó; Domain no genera
    /// aleatoriedad), marca <c>IsActive=false</c> y limpia TODO el estado 2FA (secreto,
    /// códigos, challenges). Emite <see cref="AccountDeleted"/>; el flujo de retención añade
    /// además <c>RetentionAnonymized</c> (evento del job, Application).
    /// <para>
    /// Irreversible e idempotente-inversa: una segunda llamada falla con
    /// <c>User.AlreadyAnonymized</c> (y el job de retención filtra candidatos con
    /// <see cref="IsAnonymized"/>). El placeholder debe ser un email válido DISTINTO del
    /// actual. Funciona con el usuario ya inactivo (caso de retención, H-07).
    /// </para>
    /// </summary>
    public Result Anonymize(string? placeholderEmail, PasswordHash? unusablePasswordHash, IDateTimeProvider clock, Guid? tenantId = null)
    {
        if (IsAnonymized)
            return Result.Failure(new Error("User.AlreadyAnonymized", "The account is already anonymized"));

        if (string.IsNullOrWhiteSpace(placeholderEmail))
            return Result.Failure(new Error("User.EmptyPlaceholder", "The placeholder email cannot be empty"));

        var placeholderResult = Email.Create(placeholderEmail);
        if (placeholderResult.IsFailure)
            return Result.Failure(new Error("User.InvalidPlaceholderEmail", "The placeholder email is not a valid email address"));

        if (placeholderResult.Value.Equals(Email))
            return Result.Failure(new Error("User.PlaceholderSameAsCurrentEmail", "The placeholder must differ from the current email"));

        if (unusablePasswordHash is null || string.IsNullOrEmpty(unusablePasswordHash.Value))
            return Result.Failure(new Error("User.EmptyPasswordHash", "Password hash cannot be empty"));

        Email = placeholderResult.Value;
        PasswordHash = unusablePasswordHash;
        IsActive = false;
        IsAnonymized = true;
        ClearTwoFactorState();

        AddDomainEvent(new AccountDeleted(Id, tenantId ?? Guid.Empty, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>Limpia el estado 2FA completo (desactivación US-5 y anonimización US-7/US-8).</summary>
    private void ClearTwoFactorState()
    {
        TwoFactorSecret = null;
        TwoFactorEnabled = false;
        TwoFactorConfirmedAt = null;
        _twoFactorChallenges.Clear();
        _recoveryCodes.Clear();
    }
}
