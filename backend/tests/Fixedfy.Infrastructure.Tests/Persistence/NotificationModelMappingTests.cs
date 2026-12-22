using Fixedfy.Application.Ports;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;
using NotificationOrganizationId = Fixedfy.Domain.Notification.ValueObjects.OrganizationId;
using NotificationUserId = Fixedfy.Domain.Notification.ValueObjects.UserId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 009/T2 offline (AGENTS §4, sin conexión): el mapeo de la raíz
/// <see cref="NotificationAggregate"/> (spec 009 plan §4) satisface la convención de tenant y
/// las restricciones del plan. Solo model building y compilación de consultas: la cadena de
/// diseño apunta a un puerto muerto y jamás se abre conexión (patrón de
/// <c>IncidentModelMappingTests</c>, spec 006).
/// </summary>
public sealed class NotificationModelMappingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena intencionalmente sin credenciales y jamás usada para conectar: solo model building.
    private const string DesignOnlyConnectionString = "Host=localhost;Port=1;Database=fixedfy_notifications_conv";

    [Fact]
    public void Notification_ConventionTenantFilter_IsAppliedToRealEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var notificationType = context.Model.FindEntityType(typeof(NotificationAggregate))!;
        Assert.NotNull(notificationType.GetQueryFilter());

        // Predicado compilado: la propia organización entra, la ajena NO (US-5).
        var predicate = (Func<NotificationAggregate, bool>)notificationType.GetQueryFilter()!.Compile();
        Assert.True(predicate(CreateNotification(TenantA)));
        Assert.False(predicate(CreateNotification(TenantB)));

        // SQL compilado: WHERE por el tenant y el valor del contexto activo en los parámetros.
        var sql = context.Notifications.ToQueryString();
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OrganizationId", sql, StringComparison.Ordinal);
        Assert.Contains(TenantA.ToString(), sql, StringComparison.OrdinalIgnoreCase);

        // Índice de aislamiento de la convención (mono-columna, get-or-create).
        Assert.Contains(
            notificationType.GetIndexes(),
            index => index.Properties.Count == 1 &&
                     index.Properties[0].Name == "OrganizationId");
    }

    [Fact]
    public void Notification_Mapping_TableNameAndIndexes_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var notificationType = context.Model.FindEntityType(typeof(NotificationAggregate))!;

        Assert.Equal("Notifications", notificationType.GetTableName());

        // Feed del destinatario (US-4): tenant + destinatario + marca de lectura (badge).
        var feed = Assert.Single(
            notificationType.GetIndexes(),
            index => index.Properties.Count == 3);
        Assert.False(feed.IsUnique);
        Assert.Equal("IX_Notifications_OrganizationId_RecipientUserId_ReadAt", feed.GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "RecipientUserId", "ReadAt" },
            feed.Properties.Select(property => property.Name).ToArray());

        // Cola de entrega de email (US-3): scan del job por Status, índice NORMAL (sin filtro
        // parcial: HasFilter exigiría SQL específico del motor — AGENTS §4).
        var status = Assert.Single(
            notificationType.GetIndexes(),
            index => index.Properties.Count == 1 && index.Properties[0].Name == "Status");
        Assert.False(status.IsUnique);
        Assert.Equal("IX_Notifications_Status", status.GetDatabaseName());
        Assert.Null(status.GetFilter());
    }

    [Fact]
    public void Notification_Columns_MatchContract()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));
        var notificationType = context.Model.FindEntityType(typeof(NotificationAggregate))!;

        // PK: Id (VO convertido a Guid, nunca generado por la BD).
        var id = notificationType.FindProperty("Id")!;
        Assert.Equal(typeof(Guid), id.GetValueConverter()!.ProviderClrType);
        Assert.Equal(new[] { "Id" }, notificationType.FindPrimaryKey()!.Properties.Select(p => p.Name).ToArray());

        // Tenant y destinatario: Guids opacos no nullable (VOs con conversión), SIN FK.
        Assert.Equal(typeof(Guid), notificationType.FindProperty("OrganizationId")!.GetValueConverter()!.ProviderClrType);
        Assert.False(notificationType.FindProperty("OrganizationId")!.IsNullable);
        Assert.Equal(typeof(Guid), notificationType.FindProperty("RecipientUserId")!.GetValueConverter()!.ProviderClrType);
        Assert.False(notificationType.FindProperty("RecipientUserId")!.IsNullable);
        Assert.Empty(notificationType.GetForeignKeys());
        Assert.Null(notificationType.FindOwnership());

        // Máquina de estados: enums planos requeridos (EF los persiste como int por convención;
        // el store type lo ejercitan los dual-BD en los motores reales).
        foreach (var enumProperty in new[] { "Type", "Channel", "Status" })
        {
            var property = notificationType.FindProperty(enumProperty)!;
            Assert.False(property.IsNullable);
            Assert.True(property.ClrType.IsEnum);
        }

        Assert.False(notificationType.FindProperty("Attempts")!.IsNullable);

        // Código técnico del último fallo: opcional, ≤64 (códigos cortos, sin PII).
        var lastErrorCode = notificationType.FindProperty("LastErrorCode")!;
        Assert.True(lastErrorCode.IsNullable);
        Assert.Equal(64, lastErrorCode.GetMaxLength());

        // Incidente origen: Guid OPACO nullable (null = aviso sin incidente); PayloadRef ≤16.
        var incidentId = notificationType.FindProperty("IncidentId")!;
        Assert.True(incidentId.IsNullable);
        Assert.Equal(typeof(Guid?), incidentId.ClrType);

        var payloadRef = notificationType.FindProperty("PayloadRef")!;
        Assert.True(payloadRef.IsNullable);
        Assert.Equal(16, payloadRef.GetMaxLength());

        // Sellos temporales: OccurredAt requerido; SentAt/ReadAt nullable.
        Assert.False(notificationType.FindProperty("OccurredAt")!.IsNullable);
        Assert.True(notificationType.FindProperty("SentAt")!.IsNullable);
        Assert.True(notificationType.FindProperty("ReadAt")!.IsNullable);

        // Consumidor terminal (v1): sin eventos de dominio en el modelo.
        Assert.Null(notificationType.FindNavigation("DomainEvents"));
    }

    [Fact]
    public void Notification_CreateScript_IsEngineNeutralShape()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        // El DDL lo deriva cada proveedor del mapping (uuid/timestamptz en Postgres, TEXT en
        // SQLite): se asserta la presencia de tabla e índices nombrados, no el string del motor.
        var script = context.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE \"Notifications\"", script, StringComparison.Ordinal);
        Assert.Contains("IX_Notifications_OrganizationId_RecipientUserId_ReadAt", script, StringComparison.Ordinal);
        Assert.Contains("IX_Notifications_Status", script, StringComparison.Ordinal);

        // La tabla de notificaciones es standalone: el segmento del DDL de Notifications no
        // referencia otras tablas (el resto del script puede tener FKs de contextos anteriores).
        var start = script.IndexOf("CREATE TABLE \"Notifications\"", StringComparison.Ordinal);
        var end = script.IndexOf("CREATE TABLE", start + 1, StringComparison.Ordinal);
        var notificationsDdl = end < 0 ? script[start..] : script[start..end];
        Assert.DoesNotContain("REFERENCES", notificationsDdl, StringComparison.Ordinal);
    }

    private static FixedfyDbContext CreateContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseNpgsql(DesignOnlyConnectionString)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private static NotificationAggregate CreateNotification(Guid organizationId)
    {
        var clock = new FixedTestClock(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
        return NotificationAggregate.ForIncidentAssignedInApp(
            Fixedfy.Domain.Notification.ValueObjects.NotificationId.Create(),
            NotificationOrganizationId.From(organizationId),
            NotificationUserId.From(Guid.NewGuid()),
            Guid.NewGuid(),
            clock.UtcNow,
            clock);
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
