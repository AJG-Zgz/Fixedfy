using Fixedfy.Domain.Notification;
using Fixedfy.Domain.Notification.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Fixedfy.Infrastructure.Persistence.Configurations;

/// <summary>
/// Mapeo EF agnóstico de <see cref="Notification"/> (spec 009, plan §4; tarea T2). Raíz del
/// contexto Notification mapeada STANDALONE y SIN FKs (integridad lógica, patrón 006/008): el
/// <c>IncidentId</c> es un Guid OPACO del contexto Ticketing y el <c>RecipientUserId</c> un Guid
/// opaco de Identity — ninguna referencia física a <c>Incidents</c>/<c>Users</c> (los contextos
/// no se cruzan, AGENTS §2/§3; la dirección de email se resuelve por JOIN en la entrega).
/// Declara la propiedad <c>OrganizationId</c> (no nullable, VO con conversión a <c>Guid</c>),
/// por lo que <see cref="TenantModelConvention"/> le aplica el filtro global de tenant y el
/// índice mono-columna de aislamiento automáticamente (mismo patrón que
/// <see cref="IncidentConfiguration"/>): NO se desactiva la convención ni se declara un segundo
/// filtro.
/// </summary>
/// <remarks>
/// <para>
/// <b>Índices del plan 009 §4</b>: compuesto <c>(OrganizationId, RecipientUserId, ReadAt)</c>
/// para el feed del usuario (US-4: filtro por tenant + destinatario + badge de no leídas) y
/// mono-columna <c>Status</c> para la cola de entrega de email del job (US-3: scan de
/// <c>Pending</c> cross-tenant). <b>Índice SIN filtro parcial</b> (decisión documentada): un
/// índice parcial exigiría expresión SQL específica del motor (<c>HasFilter</c>) — prohibido por
/// AGENTS §4 (EF agnóstico); el índice normal es portable y suficiente a este volumen.
/// </para>
/// <para>
/// <b>Enums planos a int</b> (conversión por defecto de EF): <see cref="NotificationType"/>,
/// <see cref="NotificationChannel"/> y <see cref="NotificationStatus"/> son enums sin
/// comportamiento (decisión del Domain de T1, ver NotificationType) — se persisten como enteros,
/// portable en dual-BD sin columna-length ni catálogo de strings.
/// </para>
/// <para>
/// <b>Longitudes</b>: <c>PayloadRef</c> ≤16 (misma medida que la reference del incidente,
/// <c>IncidentConfiguration.ReferenceMaxLength</c>); <c>LastErrorCode</c> ≤64 (códigos técnicos
/// cortos del contexto, jamás mensajes con datos del usuario — sin PII, spec §6). Sin SQL de
/// motor y sin value converters «extra»: los VOs usan <c>HasConversion</c> al tipo proveedor
/// (patrón de 002/005/006).
/// </para>
/// </remarks>
public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    /// <summary>Longitud de columna de la reference transportada (solo IncidentCreated): misma
    /// medida que la columna Reference de <c>Incidents</c> (el VO sigue siendo la autoridad).</summary>
    public const int PayloadRefMaxLength = IncidentConfiguration.ReferenceMaxLength;

    /// <summary>Longitud de columna del código técnico del último fallo de entrega (sin PII).</summary>
    public const int LastErrorCodeMaxLength = 64;

    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications");
        builder.HasKey(notification => notification.Id);

        builder.Property(notification => notification.Id)
            .HasConversion(id => id.Value, value => NotificationId.From(value))
            .ValueGeneratedNever();

        // Tenant propietario (VO convertido a Guid, no nullable): la convención de tenant aplica
        // filtro global + índice de aislamiento (ver remarks de la clase).
        builder.Property(notification => notification.OrganizationId)
            .HasConversion(id => id.Value, value => OrganizationId.From(value))
            .IsRequired();

        // Destinatario (Guid opaco de Identity): el email real se resuelve por JOIN en la
        // entrega (T2) — jamás persistido (sin PII, spec §6).
        builder.Property(notification => notification.RecipientUserId)
            .HasConversion(id => id.Value, value => UserId.From(value))
            .IsRequired();

        builder.Property(notification => notification.Type).IsRequired();
        builder.Property(notification => notification.Channel).IsRequired();
        builder.Property(notification => notification.Status).IsRequired();

        // Intentos CONSUMIDOS de la entrega email (el invariante <= MaxAttempts vive en Domain).
        builder.Property(notification => notification.Attempts).IsRequired();

        builder.Property(notification => notification.LastErrorCode)
            .HasMaxLength(LastErrorCodeMaxLength);

        // Guid opaco del incidente origen (Ticketing): NULL = aviso sin incidente (no existe en v1).
        builder.Property(notification => notification.IncidentId);

        builder.Property(notification => notification.PayloadRef)
            .HasMaxLength(PayloadRefMaxLength);

        builder.Property(notification => notification.OccurredAt).IsRequired();
        builder.Property(notification => notification.SentAt);
        builder.Property(notification => notification.ReadAt);

        // Sin eventos de dominio en v1 (consumidor terminal): fuera del modelo.
        builder.Ignore(notification => notification.DomainEvents);

        // Feed del destinatario (US-4): filtro por tenant + destinatario + marca de lectura
        // (badge de no leídas). ReadAt es nullable: ambos motores aceptan la columna en el índice.
        builder.HasIndex(notification => new { notification.OrganizationId, notification.RecipientUserId, notification.ReadAt })
            .HasDatabaseName("IX_Notifications_OrganizationId_RecipientUserId_ReadAt");

        // Cola de entrega de email (US-3): scan del job por Status (Pending). Índice normal SIN
        // filtro parcial (portable, ver remarks de la clase).
        builder.HasIndex(notification => notification.Status)
            .HasDatabaseName("IX_Notifications_Status");

        // Sin FK a Organizations/Incidents/Users (integridad lógica, patrón 006/008): ninguna
        // relación EF se declara y ninguna consulta de este contexto las necesita.
    }
}
