using System.Globalization;
using System.Text.Json;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 007/T3 dual-BD (AGENTS §4: Postgres + SQL Server): la migración aditiva
/// <c>AddIncidentLifecycle</c> (estructura REAL: tablas/columnas/PK compuesta/índices/SIN FK),
/// la GUARDIA de transición bajo conflicto paralelo REAL (dos writers con contexto/conexión
/// propios → exactamente un <c>true</c>), el CONTADOR del round-robin bajo concurrencia REAL
/// (N consumos paralelos — cada tarea con su PROPIO contexto y SU transacción, commit del caso
/// de uso vía <c>EfIncidentRepository.SaveChangesAsync</c> — rotación completa, sin índice
/// repetido por turno: validación del read-your-own-writes del candado de fila), el TIMELINE
/// dual (orden DESC + ventana ≤50 sobre el motor real — la parte que SQLite no puede validar —
/// e internos filtrados por flag) y el AISLAMIENTO cross-tenant en guard/pool/timeline.
/// Mismo patrón de <c>IncidentDualDatabaseTests</c> (spec 006): cadena del entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>)
/// con SOLO el nombre de base de datos sustituido por una BD efímera
/// <c>fixedfy_lifecycle_&lt;guid&gt;</c>; <c>MigrateAsync()</c> al crear y
/// <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el test falla con mensaje claro:
/// excluir en local con <c>--filter "Requires!=docker"</c>.
/// </summary>
public sealed class IncidentLifecycleDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly DateTimeOffset Base = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    // ---------- 1. Migración aditiva en el motor real (estructura) ----------

    /// <summary>
    /// La migración se aplica en el motor real y deja la estructura EXACTA: tablas
    /// <c>IncidentComments</c>/<c>AssignmentCounters</c>; las columnas
    /// <c>AssignedTo</c>/<c>AssignedAt</c> en <c>Incidents</c> NULLABLE (sin backfill); PK
    /// COMPUESTA <c>(OrganizationId, CategoryId)</c> en el contador; el índice compuesto de
    /// lectura de la conversación y el índice de aislamiento del contador; y NINGUNA FK
    /// (integridad lógica, patrón 006). Consultas agnósticas sobre
    /// <c>information_schema</c> (y catálogo del motor SOLO para la existencia de índices).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_AppliesOnRealEngine_WithLifecycleStructure(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        // Tablas nuevas del ciclo de vida.
        Assert.Equal(2, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.tables " +
            "WHERE table_name IN ('IncidentComments', 'AssignmentCounters')"));

        // Columnas del ciclo de vida sobre Incidents: NULLABLE (aditiva, sin backfill).
        Assert.Equal(2, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.columns " +
            "WHERE table_name = 'Incidents' AND column_name IN ('AssignedTo', 'AssignedAt') " +
            "AND is_nullable = 'YES'"));

        // PK compuesta del contador, en ORDEN declarado (OrganizationId, CategoryId).
        Assert.Equal(
            new[] { "OrganizationId", "CategoryId" },
            await database.ExecuteListAsync(
                "SELECT kcu.column_name " +
                "FROM information_schema.table_constraints tc " +
                "JOIN information_schema.key_column_usage kcu " +
                "  ON tc.constraint_name = kcu.constraint_name AND tc.table_name = kcu.table_name " +
                "WHERE tc.table_name = 'AssignmentCounters' AND tc.constraint_type = 'PRIMARY KEY' " +
                "ORDER BY kcu.ordinal_position"));

        // Índices: compuesto de la conversación + aislamiento del contador (existencia).
        Assert.Equal(1, await database.CountIndexAsync(
            provider, "IncidentComments", "IX_IncidentComments_OrganizationId_IncidentId_CreatedAt"));
        Assert.Equal(1, await database.CountIndexAsync(
            provider, "AssignmentCounters", "IX_AssignmentCounters_OrganizationId"));

        // SIN FK: integridad lógica (jamás cascadas), patrón 006.
        Assert.Equal(0, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.table_constraints " +
            "WHERE constraint_type = 'FOREIGN KEY' " +
            "AND table_name IN ('IncidentComments', 'AssignmentCounters')"));
    }

    // ---------- 2. Guard de transición bajo conflicto paralelo REAL ----------

    /// <summary>
    /// Dos writers concurrentes (cada uno con su PROPIO <c>DbContext</c>/conexión, como las
    /// peticiones reales) intentan la MISMA arista <c>Open→InProgress</c> del mismo incidente
    /// con el mismo <c>expectedFrom</c>: el UPDATE condicional se serializa en el candado de
    /// fila del motor → EXACTAMENTE un <c>true</c>; el perdedor <c>false</c> con la mutación
    /// DESACOPLADA y el estado final de BD = el del GANADOR (su sello temporal), sin corrupción.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Guard_UnderParallelTransition_ExactlyOneWriterWins(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenant = await SeedTenantWithAgentAsync(database, agentCount: 1);
        var incident = await SeedOpenIncidentAsync(database, tenant);

        // Cada writer carga su PROPIA copia de la raíz (Open) desde su propio contexto.
        await using var firstContext = database.CreateContext(new TestTenantContext(tenant));
        await using var secondContext = database.CreateContext(new TestTenantContext(tenant));
        var first = await new EfIncidentRepository(firstContext).GetAsync(
            incident.Id, TicketingOrganizationId.From(tenant));
        var second = await new EfIncidentRepository(secondContext).GetAsync(
            incident.Id, TicketingOrganizationId.From(tenant));
        Assert.NotNull(first);
        Assert.NotNull(second);

        var firstStamp = Base.AddMinutes(1);
        var secondStamp = Base.AddMinutes(2);
        Assert.True(first!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Guid.NewGuid()), new TestClock(firstStamp)).IsSuccess);
        Assert.True(second!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Guid.NewGuid()), new TestClock(secondStamp)).IsSuccess);

        // Ambos guardias en paralelo REAL (conexiones propias): el UPDATE condicional
        // WHERE Status = Open solo puede afectar a una transacción.
        var results = await Task.WhenAll(
            new EfIncidentStatusGuard(firstContext).SaveWithStatusGuardAsync(first, IncidentStatus.Open),
            new EfIncidentStatusGuard(secondContext).SaveWithStatusGuardAsync(second, IncidentStatus.Open));

        Assert.Equal(1, results.Count(result => result)); // exactamente un ganador
        Assert.Equal(1, results.Count(result => !result)); // exactamente un perdedor

        // Higiene del perdedor: mutación rechazada desacoplada (nada pendiente que escribir).
        var loserContext = results[0] ? secondContext : firstContext;
        var loser = results[0] ? second! : first!;
        Assert.Equal(EntityState.Detached, loserContext.Entry(loser).State);

        // Estado final SIN corrupción: el del GANADOR (su estado y SU sello temporal).
        await using var verify = database.CreateContext(new TestTenantContext(tenant));
        var persisted = await verify.Incidents.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("InProgress", persisted.Status.Value);
        Assert.Equal(results[0] ? firstStamp : secondStamp, persisted.UpdatedAt);
    }

    // ---------- 3. Contador del round-robin bajo concurrencia REAL ----------

    /// <summary>
    /// Ocho <c>NextAsync</c> PARALELOS (cada tarea con su PROPIO <c>DbContext</c> y SU
    /// transacción ambiental — el patrón del caso de uso: el commit lo hace
    /// <c>EfIncidentRepository.SaveChangesAsync</c> — replicando el test del contador de 006)
    /// sobre el mismo <c>(OrganizationId, CategoryId)</c> con <c>poolCount</c> REAL (el pool
    /// resuelto de 3 agentes sembrados): todos los índices caen en 0..2 con la rotación COMPLETA
    /// repetida (multiset exacto 0×3, 1×3, 2×2 — ningún par de tareas recibe el mismo índice en
    /// el mismo turno: cada consumo avanza <c>LastNumber</c> exactamente uno, read-your-own-writes
    /// del candado de fila en ambos motores), y el estado final es consistente
    /// (<c>LastNumber</c> = <c>Version</c> = 8: cada incremento arrastra la versión).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task AssignmentCounter_UnderParallelConsumption_RotatesFullyWithoutDuplicatePerTurn(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenant = await SeedTenantWithAgentAsync(database, agentCount: PoolSize);
        var categoryId = Guid.NewGuid();

        // poolCount REAL: el pool resuelto del tenant sembrado (3 agentes activos).
        await using var poolContext = database.CreateContext(new TestTenantContext(tenant));
        var pool = await new EfAgentPoolResolver(poolContext).GetActiveAgentsAsync(tenant);
        Assert.True(pool.IsSuccess);
        Assert.Equal(PoolSize, pool.Value.Count);

        const int parallelConsumptions = 8;
        var indices = await Task.WhenAll(Enumerable
            .Range(0, parallelConsumptions)
            .Select(_ => ConsumeIndexAsync(database, tenant, categoryId)));

        // Rotación COMPLETA sobre índices válidos del pool.
        Assert.All(indices, index => Assert.InRange(index, 0, PoolSize - 1));

        // Read-your-own-writes validado: el multiset EXACTO de 8 consumos consecutivos de la
        // rotación (0,1,2 repetido) — ningún índice repetido MÁS ALLÁ del turno que le toca.
        // Si dos tareas hubieran leído el mismo LastNumber (fallo del candado de fila o del
        // re-lecto en la misma transacción), algún índice excedería su cuota del multiset.
        var counts = indices.GroupBy(index => index).ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(3, counts[0]); // turnos 1, 4, 7
        Assert.Equal(3, counts[1]); // turnos 2, 5, 8
        Assert.Equal(2, counts[2]); // turnos 3, 6

        // Estado final consistente: 8 consumos → LastNumber 8 y Version 8 (cada ExecuteUpdate
        // arrastra el token; la materialización inicial nace en 1).
        await using var verify = database.CreateContext(new TestTenantContext(tenant));
        var row = await verify.AssignmentCounters.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(tenant, row.OrganizationId);
        Assert.Equal(categoryId, row.CategoryId);
        Assert.Equal(parallelConsumptions, row.LastNumber);
        Assert.Equal(parallelConsumptions, row.Version);
    }

    /// <summary>Tamaño de pool REAL del round-robin en el test de concurrencia.</summary>
    private const int PoolSize = 3;

    /// <summary>
    /// Una tarea paralela del caso de uso REAL: contexto PROPIO (su propia conexión),
    /// consumo del índice (el contador abre SU transacción ambiental sobre ese contexto) y
    /// COMMIT del caso de uso vía <c>EfIncidentRepository.SaveChangesAsync</c> — el mismo
    /// árbol transaccional que la asignación round-robin de Application.
    /// </summary>
    private static async Task<int> ConsumeIndexAsync(DualDatabase database, Guid tenant, Guid categoryId)
    {
        await using var context = database.CreateContext(new TestTenantContext(tenant));
        var counter = new EfAssignmentCounter(context);
        var index = await counter.NextAsync(tenant, categoryId, PoolSize);
        await new EfIncidentRepository(context).SaveChangesAsync(); // commit del caso de uso
        return index;
    }

    // ---------- 4. Timeline dual (lo que SQLite no puede validar) ----------

    /// <summary>
    /// 55 AuditLogs de la incidencia con OccurredAt distintos sembrados en el motor real: la
    /// proyección devuelve EXACTAMENTE las 50 MÁS RECIENTES en orden DESC estricto (la ventana
    /// conserva el FINAL del tiempo), el actor-email resuelve por el join con Users del MISMO
    /// tenant y <c>includeInternal=false</c> omite SOLO las entradas de comentarios internos;
    /// el timeline de una incidencia de OTRO tenant es vacío desde el contexto de A (sin
    /// oráculo) y el dueño SÍ ve el suyo.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Timeline_OnRealEngine_OrdersDescendingCapsWindowAndFiltersInternals(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var seed = await SeedTwoTenantsAsync(database);
        var incidentOfA = Guid.NewGuid();
        var incidentOfB = Guid.NewGuid();

        await using (var seedContext = database.CreateContext(NullTenantContext.Instance))
        {
            for (var minute = 0; minute < 55; minute++)
            {
                seedContext.AuditLogs.Add(Log(
                    seed.TenantA,
                    incidentOfA,
                    "IncidentCommented",
                    seed.ReporterA,
                    CommentDiff(Guid.NewGuid(), isInternal: minute is 10 or 20 or 30, bodyLength: 1),
                    Base.AddMinutes(minute)));
            }

            seedContext.AuditLogs.AddRange(
                Log(seed.TenantB, incidentOfB, "IncidentCreated", seed.ReporterB, diff: null, Base),
                Log(seed.TenantB, incidentOfB, "IncidentStateChanged", seed.ReporterB, TransitionDiff("Open", "InProgress"), Base.AddMinutes(1)));
            await seedContext.SaveChangesAsync();
        }

        // Ventana ≤50, DESC estricto, conservando las MÁS RECIENTES.
        var full = await ReadTimelineAsync(database, seed.TenantA, seed.TenantA, incidentOfA, includeInternal: true);
        Assert.Equal(50, full.Count);
        Assert.Equal(Base.AddMinutes(54), full[0].At);
        Assert.Equal(Base.AddMinutes(5), full[49].At);
        Assert.Equal(full.Select(entry => entry.At).OrderByDescending(at => at).ToArray(), full.Select(entry => entry.At).ToArray());
        Assert.All(full, entry => Assert.Equal("reporter@fixedfy.test", entry.ActorEmail));

        // D9 en lectura: SOLO los tres comentarios internos (t+10, t+20, t+30) desaparecen.
        var visible = await ReadTimelineAsync(database, seed.TenantA, seed.TenantA, incidentOfA, includeInternal: false);
        Assert.Equal(47, visible.Count);
        Assert.All(visible, entry => Assert.DoesNotContain(
            entry.At,
            new[] { Base.AddMinutes(10), Base.AddMinutes(20), Base.AddMinutes(30) }));

        // Aislamiento: el timeline de la incidencia de B desde el contexto de A es VACÍO
        // (sin oráculo) y el dueño SÍ ve las dos entradas.
        Assert.Empty(await ReadTimelineAsync(database, seed.TenantA, seed.TenantB, incidentOfB, includeInternal: true));
        var own = await ReadTimelineAsync(database, seed.TenantB, seed.TenantB, incidentOfB, includeInternal: true);
        Assert.Equal(
            new[] { "IncidentStateChanged", "IncidentCreated" },
            own.Select(entry => entry.Action).ToArray());
    }

    // ---------- 5. Aislamiento cross-tenant dual (AGENTS §3/§15) ----------

    /// <summary>
    /// Las tres puertas del ciclo de vida fallan CERRADAS ante el tenant ajeno en el motor real:
    /// la guardia (contexto de B o SIN tenant sobre una raíz de A → <c>false</c>, fila intacta),
    /// el pool (contexto de A preguntando por B → vacío; el dueño SÍ resuelve el suyo) y el
    /// timeline (contexto de A con parámetro de B → vacío).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task CrossTenantAccess_FailsClosedOnGuardPoolAndTimeline(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var seed = await SeedTwoTenantsAsync(database);
        var incidentOfA = await SeedOpenIncidentAsync(database, seed.TenantA);

        // Guard: la raíz de A cargada por SU contexto; un contexto de B (y uno SIN tenant)
        // pliegan el UPDATE condicional a cero filas — nada se transiciona ni persiste.
        await using var contextA = database.CreateContext(new TestTenantContext(seed.TenantA));
        var loaded = await new EfIncidentRepository(contextA).GetAsync(
            incidentOfA.Id, TicketingOrganizationId.From(seed.TenantA));
        Assert.NotNull(loaded);
        Assert.True(loaded!.TransitionTo(
            IncidentStatus.InProgress, true, true,
            ActorId.From(Guid.NewGuid()), new TestClock(Base.AddMinutes(1))).IsSuccess);

        await using var contextB = database.CreateContext(new TestTenantContext(seed.TenantB));
        Assert.False(await new EfIncidentStatusGuard(contextB).SaveWithStatusGuardAsync(
            loaded, IncidentStatus.Open));

        await using var contextNull = database.CreateContext(NullTenantContext.Instance);
        Assert.False(await new EfIncidentStatusGuard(contextNull).SaveWithStatusGuardAsync(
            loaded, IncidentStatus.Open));

        await using var verify = database.CreateContext(new TestTenantContext(seed.TenantA));
        var persisted = await verify.Incidents.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("Open", persisted.Status.Value); // sin mutación cruzada
        Assert.Null(persisted.UpdatedAt);

        // Pool: desde A, la org de B es VACÍA (sin oráculo); desde B, su propio agente SÍ.
        var crossPool = await new EfAgentPoolResolver(contextA).GetActiveAgentsAsync(seed.TenantB);
        Assert.True(crossPool.IsSuccess);
        Assert.Empty(crossPool.Value);

        await using var ownerContextB = database.CreateContext(new TestTenantContext(seed.TenantB));
        var ownPool = await new EfAgentPoolResolver(ownerContextB).GetActiveAgentsAsync(seed.TenantB);
        Assert.True(ownPool.IsSuccess);
        Assert.Equal(new[] { seed.AgentB }, ownPool.Value.Select(actor => actor.Value).ToArray());

        // Timeline: logs de la incidencia de A; desde el contexto de A con parámetro de B,
        // VACÍO (doble barrera fail-closed); desde el dueño, las dos entradas.
        await using (var seedContext = database.CreateContext(NullTenantContext.Instance))
        {
            seedContext.AuditLogs.AddRange(
                Log(seed.TenantA, incidentOfA.Id.Value, "IncidentCreated", seed.ReporterA, diff: null, Base),
                Log(seed.TenantA, incidentOfA.Id.Value, "IncidentStateChanged", seed.AgentA, TransitionDiff("Open", "InProgress"), Base.AddMinutes(1)));
            await seedContext.SaveChangesAsync();
        }

        Assert.Empty(await ReadTimelineAsync(database, seed.TenantA, seed.TenantB, incidentOfA.Id.Value, includeInternal: true));
        var ownTimeline = await ReadTimelineAsync(database, seed.TenantA, seed.TenantA, incidentOfA.Id.Value, includeInternal: true);
        Assert.Equal(
            new[] { "IncidentStateChanged", "IncidentCreated" },
            ownTimeline.Select(entry => entry.Action).ToArray());
    }

    // ---------- helpers: sembrado ----------

    /// <summary>
    /// Incidencia abierta de la organización (taxonomía de ids aleatorios: la validez es
    /// lógica en Application — SIN FK en el esquema, patrón 006).
    /// </summary>
    private static async Task<Fixedfy.Domain.Ticketing.Incident> SeedOpenIncidentAsync(
        DualDatabase database,
        Guid tenant)
    {
        await using var seedContext = database.CreateContext(NullTenantContext.Instance);
        var incident = Fixedfy.Domain.Ticketing.Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Guid.NewGuid()),
            new TestClock(Base)).Value;

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return incident;
    }

    /// <summary>
    /// Organización nueva con <paramref name="agentCount"/> Agents activos (id real de la raíz
    /// — los ids de Organization.Provision son los que activan los filtros globales).
    /// </summary>
    private static async Task<Guid> SeedTenantWithAgentAsync(DualDatabase database, int agentCount)
    {
        await using var seedContext = database.CreateContext(NullTenantContext.Instance);
        var clock = new TestClock(Base);

        var organization = Organization.Provision(
            "Org Round Robin", $"org-rr-{Guid.NewGuid():N}", null, clock).Value;

        var agents = new List<User>();
        for (var i = 0; i < agentCount; i++)
        {
            var agent = User.Create(
                Email.Create($"agent-{i}-{Guid.NewGuid():N}@fixedfy.test").Value,
                PasswordHash.CreateFromHash("hash"),
                clock).Value;
            Assert.True(organization.AddMembership(
                agent.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);
            agents.Add(agent);
        }

        seedContext.Users.AddRange(agents);
        seedContext.Organizations.Add(organization);
        await seedContext.SaveChangesAsync();

        return organization.Id.Value;
    }

    private sealed record SeedData(
        Guid TenantA,
        Guid TenantB,
        Guid ReporterA,
        Guid AgentA,
        Guid ReporterB,
        Guid AgentB);

    /// <summary>DOS organizaciones con memberships reales de 003: A con Reporter + Agent;
    /// B con su propio Reporter + Agent (aislamiento dual-BD).</summary>
    private static async Task<SeedData> SeedTwoTenantsAsync(DualDatabase database)
    {
        await using var seedContext = database.CreateContext(NullTenantContext.Instance);
        var clock = new TestClock(Base);

        var reporterA = NewUser("reporter@fixedfy.test", clock);
        var agentA = NewUser("agent@fixedfy.test", clock);
        var reporterB = NewUser("reporter-b@fixedfy.test", clock);
        var agentB = NewUser("agent-b@fixedfy.test", clock);

        var organizationA = Organization.Provision("Org A", $"org-a-{Guid.NewGuid():N}", null, clock).Value;
        Assert.True(organizationA.AddMembership(reporterA.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);
        Assert.True(organizationA.AddMembership(agentA.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        var organizationB = Organization.Provision("Org B", $"org-b-{Guid.NewGuid():N}", null, clock).Value;
        Assert.True(organizationB.AddMembership(reporterB.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);
        Assert.True(organizationB.AddMembership(agentB.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        seedContext.Users.AddRange(reporterA, agentA, reporterB, agentB);
        seedContext.Organizations.AddRange(organizationA, organizationB);
        await seedContext.SaveChangesAsync();

        return new SeedData(
            organizationA.Id.Value,
            organizationB.Id.Value,
            reporterA.Id.Value,
            agentA.Id.Value,
            reporterB.Id.Value,
            agentB.Id.Value);

        static User NewUser(string email, TestClock clock) => User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;
    }

    /// <summary>Lectura del timeline con el contexto de <paramref name="contextTenant"/> y el
    /// parámetro de <paramref name="parameterTenant"/> (las dos barreras por separado).</summary>
    private static async Task<IReadOnlyList<TimelineEntry>> ReadTimelineAsync(
        DualDatabase database,
        Guid contextTenant,
        Guid parameterTenant,
        Guid incidentId,
        bool includeInternal)
    {
        await using var context = database.CreateContext(new TestTenantContext(contextTenant));
        return await new EfIncidentTimelineReader(context)
            .GetTimelineAsync(parameterTenant, incidentId, includeInternal);
    }

    /// <summary>Registro de auditoría con el formato EXACTO que persiste <c>EfAuditLogger</c>.</summary>
    private static AuditLogRecord Log(
        Guid tenant,
        Guid incidentId,
        string action,
        Guid actorId,
        string? diff,
        DateTimeOffset occurredAt) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            ActorId = actorId,
            Action = action,
            Entity = "Incident",
            EntityId = incidentId.ToString(),
            Diff = diff,
            OccurredAt = occurredAt,
        };

    private static string TransitionDiff(string from, string to) => JsonSerializer.Serialize(new { from, to });

    private static string CommentDiff(Guid commentId, bool isInternal, int bodyLength) => JsonSerializer.Serialize(new
    {
        commentId,
        isInternal,
        bodyLength,
    });

    // ---------- helpers: infraestructura de BD efímera ----------

    /// <summary>
    /// BD efímera por ejecución sobre el motor real (patrón de <c>IncidentDualDatabaseTests</c>).
    /// Además expone la cadena efímera para consultas RAW de estructura (information_schema).
    /// </summary>
    private sealed class DualDatabase : IAsyncDisposable
    {
        private readonly DbContextOptions<FixedfyDbContext> _options;
        private readonly ServiceProvider _provider;
        private readonly bool _isPostgres;

        private DualDatabase(DbContextOptions<FixedfyDbContext> options, ServiceProvider provider, string connectionString, bool isPostgres)
        {
            _options = options;
            _provider = provider;
            ConnectionString = connectionString;
            _isPostgres = isPostgres;
        }

        public string ConnectionString { get; }

        public static async Task<DualDatabase> CreateAsync(string provider, string connectionVariable)
        {
            var configuredConnectionString = Environment.GetEnvironmentVariable(connectionVariable);
            if (string.IsNullOrWhiteSpace(configuredConnectionString))
            {
                throw new InvalidOperationException(
                    $"Prueba pendiente: requiere un {provider} alcanzable y {connectionVariable} definida " +
                    "(service containers de CI). Excluir con --filter \"Requires!=docker\".");
            }

            var databaseName = "fixedfy_lifecycle_" + Guid.NewGuid().ToString("N");
            var connectionString = WithDatabaseName(provider, configuredConnectionString, databaseName);

            var optionsBuilder = new DbContextOptionsBuilder<FixedfyDbContext>();
            if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                optionsBuilder.UseNpgsql(connectionString);
            }
            else if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                optionsBuilder.UseSqlServer(connectionString);
            }
            else
            {
                throw new InvalidOperationException($"Proveedor de pruebas no soportado: '{provider}'.");
            }

            var options = optionsBuilder.Options;

            var services = new ServiceCollection();
            var clock = new SystemDateTimeProvider();
            services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(clock);
            services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);
            services.AddSingleton<Fixedfy.Application.Ports.ITenantContext>(NullTenantContext.Instance);
            services.AddDbContext<FixedfyDbContext>(dbOptions =>
            {
                if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
                {
                    dbOptions.UseNpgsql(connectionString);
                }
                else
                {
                    dbOptions.UseSqlServer(connectionString);
                }
            });
            var sp = services.BuildServiceProvider();

            var database = new DualDatabase(options, sp, connectionString, isPostgres: string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase));

            try
            {
                using var scope = database.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.MigrateAsync();
            }
            catch
            {
                // Limpieza best-effort si la migración falló: el error original es el relevante.
                await DeleteDatabaseQuietlyAsync(database);
                await database.DisposeAsync();
                throw;
            }

            return database;
        }

        /// <summary>
        /// Contexto de verificación con el <c>ITenantContext</c> elegido por el test (el filtro
        /// global está enraizado por instancia).
        /// </summary>
        public FixedfyDbContext CreateContext(ITenantContext tenantContext)
            => new(_options, tenantContext);

        public IServiceScope CreateScope() => _provider.CreateScope();

        /// <summary>Consulta RAW agnóstica que devuelve el valor de la primera fila/columna
        /// (verificación de estructura real del esquema — información del MOTOR, jamás en
        /// Domain/Application).</summary>
        public async Task<T> ExecuteScalarAsync<T>(string sql)
        {
            await using var connection = CreateRawConnection();
            await connection.OpenAsync();

            var command = connection.CreateCommand();
            command.CommandText = sql;
            var result = await command.ExecuteScalarAsync();

            return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
        }

        /// <summary>Consulta RAW que devuelve la primera columna de todas las filas como string
        /// (columnas de la PK compuesta, en el orden del motor).</summary>
        public async Task<List<string>> ExecuteListAsync(string sql)
        {
            await using var connection = CreateRawConnection();
            await connection.OpenAsync();

            var command = connection.CreateCommand();
            command.CommandText = sql;
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(reader.GetString(0));
            }

            return rows;
        }

        /// <summary>Existencia de un índice por nombre (catálogo del motor: pg_indexes /
        /// sys.indexes — no existe una vista agnóstica de índices).</summary>
        public Task<int> CountIndexAsync(string provider, string tableName, string indexName)
        {
            var sql = string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase)
                ? $"SELECT COUNT(*) FROM pg_indexes WHERE tablename = '{tableName}' AND indexname = '{indexName}'"
                : $"SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('{tableName}') AND name = '{indexName}'";

            return ExecuteScalarAsync<int>(sql);
        }

        private System.Data.Common.DbConnection CreateRawConnection() =>
            _isPostgres
                ? new NpgsqlConnection(ConnectionString)
                : new SqlConnection(ConnectionString);

        private static string WithDatabaseName(string provider, string connectionString, string databaseName)
        {
            if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                return new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName }
                    .ConnectionString;
            }

            if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                return new SqlConnectionStringBuilder(connectionString) { InitialCatalog = databaseName }
                    .ConnectionString;
            }

            throw new InvalidOperationException($"Proveedor de pruebas no soportado: '{provider}'.");
        }

        private static async Task DeleteDatabaseQuietlyAsync(DualDatabase database)
        {
            try
            {
                using var scope = database.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.EnsureDeletedAsync();
            }
            catch (Exception)
            {
                // Best effort: el contenedor es efímero y el fallo original manda.
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                using var scope = CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.EnsureDeletedAsync();
            }
            finally
            {
                await _provider.DisposeAsync();
            }
        }
    }

    private sealed class TestTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
