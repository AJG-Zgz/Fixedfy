using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// US-8 (spec 004): caso de uso del TICK de retención. Lo invoca el job de fondo (hosted service
/// en Api por el adaptador; el runner vive en BE-03/T6), SIN actor HTTP y SIN rate-limit. Por cada
/// candidato aplica el MISMO flujo de anonimización que <c>DeleteMyAccountCommand</c> (sin
/// contraseña, actor de sistema): desactiva todas las memberships vía las raíces, anonimiza el
/// <c>User</c>, revoca los refresh tokens y audita <c>RetentionAnonymized</c> (actor sistema,
/// tenant null, diff sin email/PII — H-14).
/// </summary>
/// <remarks>
/// <para>
/// <b>NoOp sin candidatos NO audita</b> (H-14): solo el job loguea la pasada (Serilog, BE-03/BE-04).
/// Con <c>Enabled=false</c> el tick es igualmente NoOp observable (sin leer candidatos).
/// </para>
/// <para>
/// <b>S-03 (re-validación en la ventana de la transacción)</b>: tras la lista de candidatos, el
/// estado vigente se RE-LEE por usuario (<see cref="IRetentionCandidateStore.GetMembershipStatesAsync"/>)
/// justo antes de mutar; si un admin reactivó una membership (o el usuario volvió a estar activo),
/// el candidato se descarta. El commit es el <c>SaveChanges</c> único por usuario (H3): un fallo
/// no deja estado parcial y el siguiente tick reintenta (idempotente).
/// </para>
/// <para>
/// <b>Criterio</b>: usuario inactivo + NO anonimizado + AL MENOS UNA membership y TODAS
/// <c>Deactivated</c> con <c>DeactivatedAt &lt;= now - Days</c> (umbral estricto ≥, US-8).
/// Un usuario SIN memberships no es candidato (decisión documentada: el criterio vacío
/// («todas») anonimizaría a cualquier usuario inactivo de plataforma — fail-safe a no procesar).
/// </para>
/// </remarks>
public sealed record RetentionAnonymizationTickCommand : ICommand<Result<RetentionTickResult>>;

/// <summary>Resultado observado del tick (para el log del job; nunca datos de identidad).</summary>
public sealed record RetentionTickResult(int Examined, int Anonymized, int Skipped);

public sealed class RetentionAnonymizationTickCommandHandler(
    IUserRepository users,
    IRefreshTokenStore refreshTokens,
    IPasswordHasher passwordHasher,
    IAuditLogger auditLogger,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<RetentionOptions> options,
    IRetentionCandidateStore? retentionStore = null) : IRequestHandler<RetentionAnonymizationTickCommand, Result<RetentionTickResult>>
{
    private readonly RetentionOptions _options = options.Value;

    public async Task<Result<RetentionTickResult>> Handle(
        RetentionAnonymizationTickCommand request,
        CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            // H-14: NoOp observable por logs del job; sin candidatos leídos, sin auditoría.
            return Result.Success(new RetentionTickResult(0, 0, 0));
        }

        var now = clock.UtcNow;
        // Umbral estricto (US-8): DeactivatedAt <= now - Days.
        var cutoff = now.AddDays(-_options.Days);

        var candidates = await PortGuards.Required(retentionStore)
            .GetCandidatesAsync(cutoff, cancellationToken);
        var anonymized = 0;
        var skipped = 0;

        foreach (var candidate in candidates)
        {
            bool processed;
            try
            {
                processed = await ProcessCandidateAsync(candidate.UserId, cutoff, now, cancellationToken);
            }
            catch (UserConcurrencyException)
            {
                // DB-A-02 (AUD-01, opción a): un conflicto de concurrencia de UN candidato
                // (p. ej. el Version de un refresh token del lote) NO aborta el resto del tick:
                // el candidato se salta (cuenta como skipped para el log del job) y el
                // siguiente ciclo lo reintenta (idempotencia). El fallo no se propaga fuera
                // del tick. Application no conoce EF Core (AGENTS §2): solo traduce el puerto.
                processed = false;
            }

            if (processed)
            {
                anonymized++;
            }
            else
            {
                skipped++;
            }
        }

        return Result.Success(new RetentionTickResult(candidates.Count, anonymized, skipped));
    }

    /// <summary>Re-validación S-03 + anonimización de un candidato. <c>false</c> = descartado.</summary>
    private async Task<bool> ProcessCandidateAsync(
        Guid userId,
        DateTimeOffset cutoff,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Re-lectura FRESCA del estado vigente de todas las memberships (S-03).
        var states = await PortGuards.Required(retentionStore)
            .GetMembershipStatesAsync(userId, cancellationToken);

        // Criterio estricto: ≥1 membership y TODAS desactivadas dentro del umbral.
        if (states.Count == 0
            || states.Any(state =>
                !string.Equals(state.Status, MembershipStatus.Deactivated.Value, StringComparison.Ordinal)
                || state.DeactivatedAt is null
                || state.DeactivatedAt > cutoff))
        {
            return false; // Reactivada entre selección y commit (o umbral no alcanzado): descartada.
        }

        // DB-A-01 (AUD-01): variante CON Include — el propio EfUserRepository documenta que
        // la anonimización la EXIGE: sin las colecciones hidratadas, ClearTwoFactorState()
        // (Anonymize) no vería las filas hijas y EF no emitiría sus DELETE (delete-orphan),
        // dejando huérfanos recovery codes y challenges tras el tick (V14.2.7/US-8).
        var user = await users.GetByIdWithTwoFactorStateAsync(UserId.From(userId), cancellationToken);

        // Idempotencia + re-validación del estado del usuario (S-03): anonimizado o reactivado
        // desde la selección ⇒ descartado.
        if (user is null || user.IsAnonymized || user.IsActive)
        {
            return false;
        }

        var organizations = new List<Organization>(states.Count);
        foreach (var organizationId in states.Select(state => state.OrganizationId).Distinct())
        {
            var organization = await PortGuards.Required(retentionStore)
                .GetOrganizationForSystemMutationsAsync(
                    OrganizationId.From(organizationId), cancellationToken);
            if (organization is null)
            {
                return false; // Incoherencia estado-port: descartado en este tick (fail-safe).
            }

            organizations.Add(organization);
        }

        // Desactivación vía las raíces (solo las Active; el resto ya está Deactivated).
        Guid? lastTenantId = null;
        foreach (var organization in organizations)
        {
            foreach (var membership in organization.Memberships)
            {
                if (membership.UserId != user.Id)
                {
                    continue;
                }

                lastTenantId = organization.Id.Value;

                if (!string.Equals(membership.Status.Value, MembershipStatus.Active.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                var deactivate = organization.SetStatus(membership.Id, MembershipStatus.Deactivated, clock);
                if (deactivate.IsFailure)
                {
                    return false; // Carrera no resuelta en la re-validación: nada se persiste.
                }
            }
        }

        // Placeholder canónico + hash señuelo (mismo patrón que DeleteMyAccount; Domain no genera aleatoriedad).
        var placeholder = $"deleted-{user.Id.Value:N}@anonymized.invalid";
        var unusableHash = passwordHasher.Hash("fixedfy-anonymized:" + Guid.NewGuid().ToString("N"));

        var anonymize = user.Anonymize(
            placeholder,
            PasswordHash.CreateFromHash(unusableHash),
            clock,
            tenantId: lastTenantId);
        if (anonymize.IsFailure)
        {
            return false; // Ya anonimizado en la carrera (idempotencia) u otro invariante: descartado.
        }

        await refreshTokens.RevokeAllForUserAsync(user.Id, "RetentionAnonymization", cancellationToken);

        // H3: un commit POR USUARIO — un fallo no arrastra a los demás candidatos.
        await users.SaveChangesAsync(cancellationToken);

        await PublishDomainEventsAsync(user, organizations, cancellationToken);

        // Evento del job (sin agregado): Notification/otros consumidores (009).
        await publisher.Publish(new RetentionAnonymized(user.Id, Guid.Empty, now), cancellationToken);

        // Auditoría por usuario (H-14): actor SISTEMA (null), tenant null, sin email/PII en diff.
        await auditLogger.LogAsync(
            new AuditLogEntry(
                TenantId: null,
                ActorId: null,
                Action: "RetentionAnonymized",
                Entity: "User",
                EntityId: user.Id.Value.ToString(),
                Diff: null,
                OccurredAt: now),
            cancellationToken);

        return true;
    }

    private async Task PublishDomainEventsAsync(
        User user,
        IReadOnlyList<Organization> organizations,
        CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();

        foreach (var organization in organizations)
        {
            foreach (var domainEvent in organization.DomainEvents.ToArray())
            {
                await publisher.Publish(domainEvent, cancellationToken);
            }

            organization.ClearDomainEvents();
        }
    }
}
