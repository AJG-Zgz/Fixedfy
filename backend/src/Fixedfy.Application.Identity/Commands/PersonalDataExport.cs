using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Export RGPD de datos personales del PROPIO actor (spec 004, US-6/D3/S-09). La forma del
/// resultado es el JSON del export (kebab-case lo serializa Api; la descarga la monta BE-04 con
/// <c>Content-Disposition: attachment; filename=fixedfy-data-YYYYMMDD.json</c>).
/// </summary>
/// <remarks>
/// <para>
/// Self-service estricto: <paramref name="ActorId"/> SIEMPRE del token. Rate-limit 5/hora por
/// usuario; la auditoría <c>AccountExported</c> registra el evento SIN el contenido (AuditingBehavior).
/// </para>
/// <para>
/// Gate de contraseña: con <c>PasswordChangeRequired=true</c> el gate de Api (D7/S-01) responde
/// 403 ANTES de llegar aquí — el comando NO duplica el gate (decisión documentada: el gate se
/// aplica por endpoint; el comando es solo el caso de uso).
/// </para>
/// <para>
/// <b>Auto-contención</b>: el export contiene SOLO datos del titular (perfil, 2FA sin secretos,
/// sus memberships, metadatos de sus sesiones, sus entradas de auditoría ≤365d). Nada de datos
/// de terceros ni de organizaciones ajenas; jamás secretos/hashes/tokens (prohibición §3).
/// </para>
/// </remarks>
public sealed record ExportMyDataCommand(
    Guid ActorId,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<PersonalDataExport>>;

/// <summary>Documento JSON de datos personales (estructura de US-6).</summary>
public sealed record PersonalDataExport(
    PersonalProfileEntry Profile,
    TwoFactorExportEntry TwoFactor,
    IReadOnlyList<MembershipExportEntry> Memberships,
    IReadOnlyList<SessionExportEntry> Sessions,
    IReadOnlyList<AuditTrailEntry> AuditEntries);

/// <summary>Perfil del titular (el email es un dato del propio sujeto: sí viaja en su export).</summary>
public sealed record PersonalProfileEntry(
    Guid Id,
    string Email,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt,
    bool IsActive);

/// <summary>Resumen 2FA: SIN secreto, SIN cifra, SIN hashes — solo estado y códigos restantes.</summary>
public sealed record TwoFactorExportEntry(bool Enabled, int RecoveryCodesRemaining);

/// <summary>Membership del titular con ciclo de vida completo (deactivatedAt = vigente, H-07).</summary>
public sealed record MembershipExportEntry(
    Guid OrganizationId,
    string OrganizationName,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? DeactivatedAt);

/// <summary>Metadatos de sesión (sin hashes/secretos ni IP/UA — minimización).</summary>
public sealed record SessionExportEntry(
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt);
