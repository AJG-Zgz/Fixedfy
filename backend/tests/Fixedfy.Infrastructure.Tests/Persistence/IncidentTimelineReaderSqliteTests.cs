using System.Text.Json;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 007/T3 offline (SQLite sandbox, migración real): el proyector del timeline del detalle
/// (<c>EfIncidentTimelineReader</c>, D4/US-4). Sembrando AuditLogs DIRECTAMENTE vía el
/// DbContext (patrón <c>EfAuditLogger</c>; la fuente de verdad es la auditoría escrita por
/// <c>IncidentAuditingBehavior</c> de Application), cubre: orden DESC por <c>OccurredAt</c> con
/// desempate <c>Id</c> DESC (determinista, se aplica EN MEMORIA — motores dual-BD), ventana
/// ≤50 conservando los MÁS RECIENTES, summaries estructurados por acción a partir de diffs
/// con el formato EXACTO del behavior («Creada», «Open → InProgress», «Asignada a &lt;email&gt;»,
/// «Comentario (público|interno)»), el filtrado D9 en lectura (includeInternal=false omite SOLO
/// los comentarios internos), la degradación de diffs corruptos a texto genérico (jamás el diff
/// crudo ni el body), el fallback «Asignada» cuando el asignado no resuelve en el tenant y el
/// aislamiento cross-tenant (vacío, sin oráculo).
/// </summary>
public sealed class IncidentTimelineReaderSqliteTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid CategoryId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid PriorityId = Guid.Parse("66666666-6666-6666-6666-666666666666");

    // ---------- Orden DESC + desempate Id DESC ----------

    [Fact]
    public async Task GetTimeline_OrdersByOccurredAtDescending_WithIdDescTiebreak()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentId = Guid.NewGuid();

        // La misma semilla dos veces con OccurredAt idéntico y Ids controlados: el desempate
        // del reader es Id DESC (misma ordenación que se replica aquí con Guid.CompareTo).
        var sameStampLog1 = Log(seed.TenantA, incidentId, "IncidentStateChanged",
            seed.ReporterA, TransitionDiff("Open", "InProgress"), Base, new Guid("11111111-1111-1111-1111-111111111111"));
        var sameStampLog2 = Log(seed.TenantA, incidentId, "IncidentCreated",
            seed.ReporterA, CreatedDiff(), Base, new Guid("22222222-2222-2222-2222-222222222222"));

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantA, incidentId, "IncidentCreated", seed.ReporterA, CreatedDiff(), Base.AddMinutes(-3)),
                Log(seed.TenantA, incidentId, "IncidentStateChanged", seed.ReporterA, TransitionDiff("Open", "InProgress"), Base.AddMinutes(-2)),
                Log(seed.TenantA, incidentId, "IncidentCommented", seed.AgentA, CommentDiff(commentId: Guid.NewGuid(), isInternal: false, bodyLength: 12), Base.AddMinutes(-1)),
                sameStampLog1,
                sameStampLog2);
            await seedContext.SaveChangesAsync();
        }

        var entries = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: true);

        Assert.Equal(5, entries.Count);

        // Desempate Id DESC en el instante empatado (determinista, Idéntico en todos los motores).
        var expectedTiebreak = new[] { sameStampLog1, sameStampLog2 }
            .OrderByDescending(log => log.Id)
            .Select(log => log.Action)
            .ToArray();
        Assert.Equal(expectedTiebreak, entries.Take(2).Select(entry => entry.Action).ToArray());

        // El resto, de más reciente a más antiguo.
        Assert.Equal(
            new[] { "IncidentCommented", "IncidentStateChanged", "IncidentCreated" },
            entries.Skip(2).Select(entry => entry.Action).ToArray());
        Assert.Equal(
            new[] { Base.AddMinutes(-1), Base.AddMinutes(-2), Base.AddMinutes(-3) },
            entries.Skip(2).Select(entry => entry.At).ToArray());
    }

    // ---------- Ventana ≤50 ----------

    /// <summary>55 entradas sembradas: la ventana conserva las 50 MÁS RECIENTES (DESC) — no
    /// las primeras 50 del orden natural, sino las últimas del tiempo.</summary>
    [Fact]
    public async Task GetTimeline_WindowCapsAtFifty_KeepingMostRecentEntries()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentId = Guid.NewGuid();

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            for (var minute = 0; minute < 55; minute++)
            {
                seedContext.AuditLogs.Add(Log(
                    seed.TenantA, incidentId, "IncidentCommented", seed.ReporterA,
                    CommentDiff(commentId: Guid.NewGuid(), isInternal: false, bodyLength: 1),
                    Base.AddMinutes(minute)));
            }

            await seedContext.SaveChangesAsync();
        }

        var entries = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: true);

        Assert.Equal(50, entries.Count);
        Assert.Equal(Base.AddMinutes(54), entries[0].At);
        Assert.Equal(Base.AddMinutes(5), entries[49].At);
        // Las 5 más antiguas (t+0..t+4) quedan FUERA de la ventana.
        Assert.All(entries, entry => Assert.True(entry.At >= Base.AddMinutes(5)));
    }

    // ---------- Summaries estructurados por acción (formato REAL del behavior) ----------

    [Fact]
    public async Task GetTimeline_BuildsStructuredSummaries_PerAction_FromRealDiffShape()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentId = Guid.NewGuid();

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantA, incidentId, "IncidentCreated", seed.ReporterA, CreatedDiff(), Base.AddMinutes(-4)),
                Log(seed.TenantA, incidentId, "IncidentStateChanged", seed.ReporterA, TransitionDiff("Open", "InProgress"), Base.AddMinutes(-3)),
                Log(seed.TenantA, incidentId, "IncidentAssigned", seed.AgentA, AssignedDiff(seed.AgentA), Base.AddMinutes(-2)),
                Log(seed.TenantA, incidentId, "IncidentCommented", seed.ReporterA, CommentDiff(Guid.NewGuid(), isInternal: false, bodyLength: 12), Base.AddMinutes(-1)));
            await seedContext.SaveChangesAsync();
        }

        var entries = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: true);

        Assert.Equal(
            new[] { "IncidentCommented", "IncidentAssigned", "IncidentStateChanged", "IncidentCreated" },
            entries.Select(entry => entry.Action).ToArray());
        Assert.Equal(
            new[] { "Comentario (público)", $"Asignada a agent@fixedfy.test", "Open → InProgress", "Creada" },
            entries.Select(entry => entry.Summary).ToArray());

        // El email del actor es el resuelto del MISMO tenant (D8).
        Assert.Equal(
            new[] { "reporter@fixedfy.test", "agent@fixedfy.test", "reporter@fixedfy.test", "reporter@fixedfy.test" },
            entries.Select(entry => entry.ActorEmail).ToArray());

        // El diff crudo (y su contenido — PII potencial) jamás llega a la proyección.
        Assert.All(entries, entry =>
        {
            Assert.DoesNotContain("{", entry.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("reference", entry.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("categoryId", entry.Summary, StringComparison.Ordinal);
        });
    }

    /// <summary>D9 en lectura: <c>includeInternal=false</c> omite SOLO las entradas derivadas de
    /// comentarios internos (creación, transición y comentario público siguen visibles);
    /// <c>true</c> las incluye marcando la visibilidad en el summary.</summary>
    [Fact]
    public async Task GetTimeline_IncludeInternalFlag_HidesOnlyInternalComments()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentId = Guid.NewGuid();

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantA, incidentId, "IncidentCreated", seed.ReporterA, CreatedDiff(), Base.AddMinutes(-4)),
                Log(seed.TenantA, incidentId, "IncidentStateChanged", seed.ReporterA, TransitionDiff("Open", "InProgress"), Base.AddMinutes(-3)),
                Log(seed.TenantA, incidentId, "IncidentCommented", seed.AgentA, CommentDiff(Guid.NewGuid(), isInternal: true, bodyLength: 9), Base.AddMinutes(-2)),
                Log(seed.TenantA, incidentId, "IncidentCommented", seed.ReporterA, CommentDiff(Guid.NewGuid(), isInternal: false, bodyLength: 12), Base.AddMinutes(-1)));
            await seedContext.SaveChangesAsync();
        }

        var visible = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: false);

        // Solo el comentario interno desaparece; el resto de la ventana es idéntica.
        Assert.Equal(3, visible.Count);
        Assert.Equal(
            new[] { "Comentario (público)", "Open → InProgress", "Creada" },
            visible.Select(entry => entry.Summary).ToArray());

        var full = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: true);

        Assert.Equal(4, full.Count);
        Assert.Equal(
            new[] { "Comentario (público)", "Comentario (interno)", "Open → InProgress", "Creada" },
            full.Select(entry => entry.Summary).ToArray());
        // El cuerpo jamás se proyecta: la entrada del interno solo marca la visibilidad.
        Assert.DoesNotContain("Nota interna", full[1].Summary, StringComparison.Ordinal);
    }

    /// <summary>Diff corrupto/incompleto → texto genérico de la acción (SIEMPRE presente):
    /// jamás el diff crudo ni el body; un comentario con diff ilegible NO se oculta
    /// (fail-visible: jamás un comentario público silenciosamente oculto).</summary>
    [Fact]
    public async Task GetTimeline_CorruptDiff_DegradesToGenericText_WithoutLeakingRawContent()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentId = Guid.NewGuid();

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantA, incidentId, "IncidentStateChanged", seed.ReporterA, "no-json{{{{", Base.AddMinutes(-4)),
                Log(seed.TenantA, incidentId, "IncidentAssigned", seed.AgentA, "{assignedTo: 12", Base.AddMinutes(-3)),
                Log(seed.TenantA, incidentId, "IncidentCommented", seed.ReporterA, "]]}corrupto", Base.AddMinutes(-2)),
                Log(seed.TenantA, incidentId, "IncidentCreated", seed.ReporterA, diff: null, Base.AddMinutes(-1)));
            await seedContext.SaveChangesAsync();
        }

        var entries = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: false);

        // El comentario de diff corrupto SIGUE visible (la marca interna no es confiable ⇒ no oculta).
        Assert.Equal(4, entries.Count);
        Assert.Equal(
            new[] { "Creada", "Comentario (público)", "Asignada", "Cambio de estado" },
            entries.Select(entry => entry.Summary).ToArray());

        // El contenido crudo jamás llega a la proyección (sin PII, plan §8).
        Assert.All(entries, entry =>
        {
            Assert.DoesNotContain("{", entry.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("corrupto", entry.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("assignedTo", entry.Summary, StringComparison.Ordinal);
        });
    }

    // ---------- Fallback del asignado no resuelto ----------

    /// <summary>El asignado citado en el diff ya no resuelve dentro del tenant (anonimización
    /// RGPD de 004 / id ajeno): el summary cae a «Asignada» SIN huecos — y el actor ajeno
    /// proyecta email vacío (dato interno del tenant, jamás fuera de él).</summary>
    [Fact]
    public async Task GetTimeline_UnresolvableAssignee_FallsBackToAsignada_WithoutOrphanEmail()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentId = Guid.NewGuid();
        var unknownUserId = Guid.NewGuid();

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantA, incidentId, "IncidentAssigned", seed.AgentA, AssignedDiff(unknownUserId), Base.AddMinutes(-2)),
                Log(seed.TenantA, incidentId, "IncidentAssigned", unknownUserId, AssignedDiff(seed.AgentA), Base.AddMinutes(-1)));
            await seedContext.SaveChangesAsync();
        }

        var entries = await ReadTimelineAsync(fixture, seed.TenantA, incidentId, includeInternal: true);

        Assert.Equal(2, entries.Count);

        // La entrada más reciente: actor ajeno ⇒ email vacío; el asignado (miembro) SÍ resuelve.
        Assert.Equal("Asignada a agent@fixedfy.test", entries[0].Summary);
        Assert.Equal(string.Empty, entries[0].ActorEmail);

        // El asignado ajeno NO resuelve (id indistinguible de anónimo): fallback sin huecos.
        Assert.Equal("Asignada", entries[1].Summary);
        Assert.Equal("agent@fixedfy.test", entries[1].ActorEmail);
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    /// <summary>El timeline de una incidencia de OTRO tenant es vacío (indistinguible de una
    /// sin historial — sin oráculo): el filtro global de AuditLogs Y el parámetro de
    /// organización son las dos barreras; con el contexto del dueño el timeline SÍ aparece.</summary>
    [Fact]
    public async Task GetTimeline_CrossTenantIncident_ReturnsEmptyWithoutOracle()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var seed = await SeedTenantAsync(fixture);
        var incidentOfB = Guid.NewGuid();

        await using (var seedContext = fixture.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantB, incidentOfB, "IncidentCreated", seed.ReporterB, CreatedDiff(), Base),
                Log(seed.TenantB, incidentOfB, "IncidentStateChanged", seed.ReporterB, TransitionDiff("Open", "InProgress"), Base.AddMinutes(1)));
            await seedContext.SaveChangesAsync();
        }

        // Contexto del tenant A, parámetro del tenant A: vacío.
        Assert.Empty(await ReadTimelineAsync(fixture, seed.TenantA, incidentOfB, includeInternal: true));

        // Doble barrera: contexto de A con el parámetro de B TAMBIÉN vacío (fail-closed).
        await using var contextA = fixture.CreateContext(new FakeTenantContext(seed.TenantA));
        var crossContext = await new EfIncidentTimelineReader(contextA).GetTimelineAsync(
            seed.TenantB, incidentOfB, includeInternal: true);
        Assert.Empty(crossContext);

        // El tenant propietario (SU contexto) sí ve su historial.
        var ownEntries = await ReadTimelineAsync(fixture, seed.TenantB, incidentOfB, includeInternal: true);

        Assert.Equal(2, ownEntries.Count);
        Assert.Equal(new[] { "IncidentStateChanged", "IncidentCreated" }, ownEntries.Select(entry => entry.Action).ToArray());
        Assert.All(ownEntries, entry => Assert.Equal("reporter-b@fixedfy.test", entry.ActorEmail));
    }

    // ---------- helpers ----------

    private static async Task<IReadOnlyList<TimelineEntry>> ReadTimelineAsync(
        LifecycleSqliteFixture fixture,
        Guid tenant,
        Guid incidentId,
        bool includeInternal)
    {
        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));
        return await new EfIncidentTimelineReader(context)
            .GetTimelineAsync(tenant, incidentId, includeInternal);
    }

    /// <summary>Registro de auditoría con el formato EXACTO que persiste <c>EfAuditLogger</c>
    /// alimentado por <c>IncidentAuditingBehavior</c>: Entity «Incident», EntityId = id de la
    /// incidencia, Diff JSON con las claves del behavior (ids, nunca emails ni bodies).</summary>
    private static AuditLogRecord Log(
        Guid tenant,
        Guid incidentId,
        string action,
        Guid? actorId,
        string? diff,
        DateTimeOffset occurredAt,
        Guid? id = null) => new()
        {
            Id = id ?? Guid.NewGuid(),
            TenantId = tenant,
            ActorId = actorId,
            Action = action,
            Entity = "Incident",
            EntityId = incidentId.ToString(),
            Diff = diff,
            OccurredAt = occurredAt,
        };

    // Diffs REALES (los mismos objetos anónimos que serializa IncidentAuditingBehavior).

    private static string CreatedDiff() => JsonSerializer.Serialize(new
    {
        reference = "INC-000001",
        title = "Impresora atascada",
        categoryId = CategoryId,
        priorityId = PriorityId,
    });

    private static string TransitionDiff(string from, string to) => JsonSerializer.Serialize(new
    {
        from,
        to,
    });

    private static string AssignedDiff(Guid assigneeId) => JsonSerializer.Serialize(new
    {
        assignedTo = assigneeId,
    });

    private static string CommentDiff(Guid commentId, bool isInternal, int bodyLength) => JsonSerializer.Serialize(new
    {
        commentId,
        isInternal,
        bodyLength,
    });

    private static User NewUser(string email) => User.Create(
        Email.Create(email).Value,
        PasswordHash.CreateFromHash("hash"),
        new TestClock(Base)).Value;

    private sealed record SeedData(
        Guid TenantA,
        Guid TenantB,
        Guid ReporterA,
        Guid AgentA,
        Guid ReporterB);

    /// <summary>DOS organizaciones (los ids reales son los que activan los filtros globales —
    /// patrón de <c>IncidentRepositorySqliteTests</c>): A con Reporter + Agent miembros;
    /// B con su propio Reporter.</summary>
    private static async Task<SeedData> SeedTenantAsync(LifecycleSqliteFixture fixture)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);
        var clock = new TestClock(Base);

        var reporterA = NewUser("reporter@fixedfy.test");
        var agentA = NewUser("agent@fixedfy.test");
        var reporterB = NewUser("reporter-b@fixedfy.test");

        var organizationA = Organization.Provision("Org A", $"org-a-{Guid.NewGuid():N}", null, clock).Value;
        Assert.True(organizationA.AddMembership(reporterA.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);
        Assert.True(organizationA.AddMembership(agentA.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        var organizationB = Organization.Provision("Org B", $"org-b-{Guid.NewGuid():N}", null, clock).Value;
        Assert.True(organizationB.AddMembership(reporterB.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        seedContext.Users.AddRange(reporterA, agentA, reporterB);
        seedContext.Organizations.AddRange(organizationA, organizationB);
        await seedContext.SaveChangesAsync();

        return new SeedData(organizationA.Id.Value, organizationB.Id.Value, reporterA.Id.Value, agentA.Id.Value, reporterB.Id.Value);
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
