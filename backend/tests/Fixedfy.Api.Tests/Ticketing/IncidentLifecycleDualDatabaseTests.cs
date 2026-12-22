using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.Identity;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// Alias del fixture dual-BD compartido (anidado en AuthEndpointsDualDatabaseTests, patrón de 006).
using DualDatabase = Fixedfy.Api.Tests.Identity.AuthEndpointsDualDatabaseTests.DualDatabase;

namespace Fixedfy.Api.Tests.Ticketing;

/// <summary>
/// T4b (specs/007): el MISMO contrato de ciclo de vida de incidencias (US-1…US-4) ejercitado
/// contra PostgreSQL y SQL Server REALES, sin Testcontainers — patrón de
/// <see cref="IncidentDualDatabaseTests"/> (misma <c>DualDatabase</c> reutilizada).
/// </summary>
/// <remarks>
/// <para>
/// Cubre la matriz de roles D2 completa (TenantAdmin/Agent: todas las transiciones válidas,
/// asignación, comentarios público e interno, internos y timeline completos; Reporter: SOLO
/// <c>Resolved→Closed</c>/<c>Resolved→Open</c>, sin asignar, comentario público, internos
/// JAMÁS visibles — tests de fuga en detalle y timeline), los errores del contrato
/// (409/422/403/400/404 uniformes), la auditoría (diffs <c>{from,to}</c>/<c>{assigned-to}</c>/
/// SIN body con <c>bodyLength</c>) y los gates (401 sin token, 403 del miembro sin permiso).
/// </para>
/// <para>
/// Los tests están marcados <c>[Trait("Requires","docker")]</c>: en local sin Docker no se
/// ejecutan con <c>--filter "Requires!=docker"</c>, solo compilan; las cadenas de conexión
/// llegan por <c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c>/<c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>
/// (service containers de CI o contenedores efímeros locales).
/// </para>
/// </remarks>
public sealed class IncidentLifecycleDualDatabaseTests
{
    private const string IncidentsPath = "/api/v1/incidents";

    private const string Password = "Admin123!";
    private const string AdminEmail = "admin@fixedfy.test";
    private const string TemporalPassword = "Temporal9$";
    private const string MemberPassword = "ClaveMiembro9$";

    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly WebApplicationFactoryClientOptions CookieLessClient = new()
    {
        HandleCookies = false,
        AllowAutoRedirect = false,
    };

    // ------------------------------------------------------------------ US-1: transición

    /// <summary>US-1: Agent <c>Open→InProgress</c> (200, estado mutado), auditado
    /// <c>IncidentStateChanged</c> con diff <c>{from,to}</c> del actor real SIN emails, y el
    /// timeline del detalle proyecta la entrada (D4).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Transition_AgentOpenToInProgress_Returns200WithStateAuditAndTimeline(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentId, agentToken) = await InviteMemberAsync(client, adminToken, "agent-lifecycle@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Impresora atascada", "No imprime desde ayer.", categoryId, priorityId);

        using var response = await TransitionAsync(client, agentToken, incidentId, "in-progress");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(incidentId, body.GetProperty("id").GetGuid());
        Assert.Equal("InProgress", body.GetProperty("status").GetString());
        Assert.NotNull(body.GetProperty("updated-at").GetString());
        Assert.True(body.TryGetProperty("assigned-to", out var assignedTo));
        Assert.True(assignedTo.ValueKind is JsonValueKind.Null);
        Assert.Equal(AdminEmail, body.GetProperty("created-by-email").GetString());

        // Auditoría §10: IncidentStateChanged con actor real y diff {from,to} sin PII.
        var audit = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentStateChanged"));
        Assert.Equal(TenantA, audit.TenantId);
        Assert.Equal(agentId, audit.ActorId);
        Assert.Equal(incidentId.ToString(), audit.EntityId);
        Assert.Contains("\"from\":\"Open\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"to\":\"InProgress\"", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("agent-lifecycle@fixedfy.test", audit.Diff, StringComparison.Ordinal);

        // D4: el timeline del detalle proyecta la transición con summary estructurado.
        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        var timeline = JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("timeline");
        var entry = Assert.Single(timeline.EnumerateArray(), e => e.GetProperty("action").GetString() == "IncidentStateChanged");
        Assert.Equal("Open → InProgress", entry.GetProperty("summary").GetString());
        Assert.Equal("agent-lifecycle@fixedfy.test", entry.GetProperty("actor-email").GetString());
    }

    /// <summary>US-1/D5: la máquina rechaza con 409 <c>InvalidTransition</c> el cierre reabierto
    /// (<c>Closed</c> es terminal) y el salto no declarado (<c>Open→Resolved</c>), sin mutar estado.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable, "ClosedTerminal")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "ClosedTerminal")]
    [InlineData("Postgres", PostgresConnectionVariable, "UndeclaredJump")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "UndeclaredJump")]
    [Trait("Requires", "docker")]
    public async Task Transition_InvalidMachineMove_Returns409InvalidTransition(
        string provider,
        string connectionVariable,
        string scenario)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-machine@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);

        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Incidente máquina", "Descripción.", categoryId, priorityId);
        string expectedFinalStatus;
        if (scenario == "ClosedTerminal")
        {
            Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "in-progress")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "resolved")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "closed")).StatusCode);
            expectedFinalStatus = "Closed";
        }
        else
        {
            expectedFinalStatus = "Open";
        }

        var target = scenario == "ClosedTerminal" ? "open" : "resolved";
        using var response = await TransitionAsync(client, adminToken, incidentId, target);
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("InvalidTransition", code);

        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.Equal(
            expectedFinalStatus,
            JsonDocument.Parse(await detail.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());
    }

    /// <summary>US-1/D2: el Reporter confirma el cierre (<c>Resolved→Closed</c>) y reabre
    /// (<c>Resolved→Open</c>) con 200; la auditoría registra al Reporter como actor.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Transition_ReporterConfirmsCloseAndReopens_Returns200WithReporterAsActor(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var adminId = await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-confirm@fixedfy.test", "Agent");
        var (reporterId, reporterToken) = await InviteMemberAsync(client, adminToken, "reporter-confirm@fixedfy.test", "Reporter");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);

        // Confirma el cierre: Resolved → Closed (el Actor del diff es el Reporter).
        var closedId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Cierre confirmado", "Descripción.", categoryId, priorityId);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, closedId, "in-progress")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, closedId, "resolved")).StatusCode);
        using var closed = await TransitionAsync(client, reporterToken, closedId, "closed");
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Equal("Closed", JsonDocument.Parse(await closed.Content.ReadAsStringAsync())
            .RootElement.GetProperty("status").GetString());

        // Reabre: Resolved → Open.
        var reopenedId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Reabierta por Reporter", "Descripción.", categoryId, priorityId);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, reopenedId, "in-progress")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, reopenedId, "resolved")).StatusCode);
        using var reopened = await TransitionAsync(client, reporterToken, reopenedId, "open");
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Equal("Open", JsonDocument.Parse(await reopened.Content.ReadAsStringAsync())
            .RootElement.GetProperty("status").GetString());

        // La auditoría registra AMBAS transiciones del Reporter (los diffs {from,to} del actor).
        var reporterTransitions = (await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentStateChanged"))
            .Where(audit => audit.ActorId == reporterId)
            .ToList();
        Assert.Equal(2, reporterTransitions.Count);
        Assert.All(reporterTransitions, audit => Assert.NotEqual(adminId, audit.ActorId));
        Assert.Contains(reporterTransitions, audit => audit.Diff!.Contains("\"to\":\"Closed\"", StringComparison.Ordinal));
        Assert.Contains(reporterTransitions, audit => audit.Diff!.Contains("\"to\":\"Open\"", StringComparison.Ordinal));
    }

    /// <summary>US-1/D2: el Reporter NO transiciona aristas de operador
    /// (<c>Open→InProgress</c>, <c>Resolved→InProgress</c>): 403 <c>TransitionForbidden</c> sin mutar estado.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable, "OpenToInProgress")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "OpenToInProgress")]
    [InlineData("Postgres", PostgresConnectionVariable, "ResolvedToInProgress")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "ResolvedToInProgress")]
    [Trait("Requires", "docker")]
    public async Task Transition_ReporterOnOperatorEdges_Returns403TransitionForbidden(
        string provider,
        string connectionVariable,
        string scenario)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-operator@fixedfy.test", "Agent");
        var (_, reporterToken) = await InviteMemberAsync(client, adminToken, "reporter-operator@fixedfy.test", "Reporter");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);

        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Arista de operador", "Descripción.", categoryId, priorityId);
        if (scenario == "ResolvedToInProgress")
        {
            Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "in-progress")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "resolved")).StatusCode);
        }

        using var response = await TransitionAsync(client, reporterToken, incidentId, "in-progress");
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("TransitionForbidden", code);

        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.Equal(
            scenario == "ResolvedToInProgress" ? "Resolved" : "Open",
            JsonDocument.Parse(await detail.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());
    }

    /// <summary>US-1: un <c>to</c> fuera del catálogo kebab (incluida la forma PascalCase) →
    /// 400 <c>ValidationFailed</c> del validador FluentValidation con error por campo.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable, "reopened")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "reopened")]
    [InlineData("Postgres", PostgresConnectionVariable, "InProgress")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "InProgress")]
    [Trait("Requires", "docker")]
    public async Task Transition_UnknownKebabTarget_Returns400ValidationFailed(
        string provider,
        string connectionVariable,
        string target)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Objetivo raro", "Descripción.", categoryId, priorityId);

        using var response = await TransitionAsync(client, adminToken, incidentId, target);
        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(problem.TryGetProperty("errors", out var errors));
        // La clave de errors es el nombre de la propiedad del COMANDO en kebab (TargetStatus),
        // no la del cuerpo JSON — misma política que 006 ("description-markdown").
        Assert.True(errors.TryGetProperty("target-status", out _), "Falta el campo 'target-status' en errors.");
    }

    /// <summary>US-1 (sin oráculo): transición sobre id inexistente y de OTRO tenant devuelven
    /// el MISMO 404 <c>IncidentNotFound</c> (mismo código y mismo detail).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Transition_UnknownAndCrossTenantId_ReturnUniform404(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-t4b-transition");
        var (categoryB, _, priorityB, _) = await SeedTaxonomyAndGetFirstActiveAsync(client, adminBToken);
        var foreignId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminBToken, "Incidente de B", "Solo de B.", categoryB, priorityB);

        using var unknown = await TransitionAsync(client, adminToken, Guid.NewGuid(), "in-progress");
        using var crossTenant = await TransitionAsync(client, adminToken, foreignId, "in-progress");

        var (unknownStatus, unknownCode, unknownProblem) = await TaxonomyTestSupport.ReadProblemAsync(unknown);
        var (crossStatus, crossCode, crossProblem) = await TaxonomyTestSupport.ReadProblemAsync(crossTenant);

        Assert.Equal(HttpStatusCode.NotFound, unknownStatus);
        Assert.Equal(HttpStatusCode.NotFound, crossStatus);
        Assert.Equal("IncidentNotFound", unknownCode);
        Assert.Equal(unknownCode, crossCode);
        Assert.Equal(unknownProblem.GetProperty("detail").GetString(), crossProblem.GetProperty("detail").GetString());
        Assert.DoesNotContain(foreignId.ToString(), await crossTenant.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>US-1 (carrera paralela sobre el motor REAL): dos transiciones concurrentes
    /// producen EXACTAMENTE un 200; la perdedora recibe 409 <c>InvalidTransition</c> (guard
    /// <c>UPDATE … WHERE status=@from</c>), el estado final es el del ganador y la auditoría
    /// registra un éxito y un intento fallido forense.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Transition_ParallelRequests_ExactlyOneWinsWithConsistentState(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-race@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Carrera de transición", "Descripción.", categoryId, priorityId);

        var first = TransitionAsync(client, agentToken, incidentId, "in-progress");
        var second = TransitionAsync(client, agentToken, incidentId, "in-progress");
        await Task.WhenAll(first, second);

        using var responseA = first.Result;
        using var responseB = second.Result;
        var statuses = new[] { responseA.StatusCode, responseB.StatusCode };

        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Conflict));
        var loser = responseA.StatusCode == HttpStatusCode.Conflict ? responseA : responseB;
        var (loserStatus, loserCode, _) = await TaxonomyTestSupport.ReadProblemAsync(loser);
        Assert.Equal(HttpStatusCode.Conflict, loserStatus);
        Assert.Equal("InvalidTransition", loserCode);

        // Estado final = ganador (InProgress), sin estado corrupto.
        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.Equal("InProgress", JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("status").GetString());

        // Auditoría: exactamente un IncidentStateChanged (ganador) y UN intento forense fallido.
        var transitions = await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentStateChanged");
        var failures = await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentTransitionFailed");
        Assert.Single(transitions);
        Assert.Single(failures);
        Assert.Equal(incidentId.ToString(), transitions.Single().EntityId);
    }

    /// <summary>US-2 (carrera paralela de ASIGNACIÓN sobre el motor REAL, spec 017/BE-INTEG-01):
    /// dos assign manuales concurrentes sobre una incidencia SIN asignar → EXACTAMENTE un 200;
    /// la perdedora recibe 409 <c>AlreadyAssigned</c> (guard <c>UPDATE … WHERE Id AND org AND
    /// AssignedTo IS NULL</c>: 0 filas, el arbitraje es la BD), el estado final es el del
    /// ganador y la auditoría registra EXACTAMENTE un <c>IncidentAssigned</c> (diff
    /// <c>{assignedTo}</c>) y UN intento forense <c>IncidentAssignFailed</c> — la perdedora de la
    /// carrera no publica eventos ni duplica el diff de éxito.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_ParallelRequests_ExactlyOneWinsWithConsistentState(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentId, _) = await InviteMemberAsync(client, adminToken, "agent-assign-race@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Carrera de asignación", "Descripción.", categoryId, priorityId);

        var json = $$"""{"assignee-id":"{{agentId}}"}""";
        var first = AssignAsync(client, adminToken, incidentId, json);
        var second = AssignAsync(client, adminToken, incidentId, json);
        await Task.WhenAll(first, second);

        using var responseA = first.Result;
        using var responseB = second.Result;
        var statuses = new[] { responseA.StatusCode, responseB.StatusCode };

        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Conflict));
        var loser = responseA.StatusCode == HttpStatusCode.Conflict ? responseA : responseB;
        var (loserStatus, loserCode, _) = await TaxonomyTestSupport.ReadProblemAsync(loser);
        Assert.Equal(HttpStatusCode.Conflict, loserStatus);
        Assert.Equal("AlreadyAssigned", loserCode);

        // Estado final = ganador: asignado al Agent, SIN estado corrupto (ni doble write).
        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        var detailBody = JsonDocument.Parse(await detail.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(agentId, detailBody.GetProperty("assigned-to").GetGuid());
        Assert.NotNull(detailBody.GetProperty("assigned-at").GetString());

        // Auditoría: EXACTAMENTE un IncidentAssigned (ganador, diff {assignedTo}) y UN
        // IncidentAssignFailed (perdedora forense; entityId null porque nada cambió).
        var assignments = await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentAssigned");
        var failures = await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentAssignFailed");
        Assert.Single(assignments);
        Assert.Single(failures);
        Assert.Equal(incidentId.ToString(), assignments.Single().EntityId);
        Assert.Contains($"\"assignedTo\":\"{agentId}\"", assignments.Single().Diff, StringComparison.Ordinal);
        Assert.Contains("AlreadyAssigned", failures.Single().Diff, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ US-2: asignación

    /// <summary>US-2: asignación manual por el Admin (200 con <c>assigned-to</c>/<c>assigned-at</c>),
    /// auditada <c>IncidentAssigned</c> con diff <c>{assigned-to}</c> SOLO ids (sin emails), y
    /// visible en lista (<c>assigned-to</c>/<c>assigned-to-email</c>) y detalle.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_ManualByAdmin_Returns200WithFieldsAuditAndChips(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var adminId = await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentId, _) = await InviteMemberAsync(client, adminToken, "agent-assign@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Asignación manual", "Descripción.", categoryId, priorityId);

        using var response = await AssignAsync(client, adminToken, incidentId, $$"""{"assignee-id":"{{agentId}}"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(agentId, body.GetProperty("assigned-to").GetGuid());
        Assert.NotNull(body.GetProperty("assigned-at").GetString());
        Assert.Equal("Open", body.GetProperty("status").GetString());

        // Auditoría §10: IncidentAssigned con diff {assigned-to} solo ids (sin emails, D8).
        var audit = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentAssigned"));
        Assert.Equal(adminId, audit.ActorId);
        Assert.Equal(incidentId.ToString(), audit.EntityId);
        Assert.Contains($"\"assignedTo\":\"{agentId}\"", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("agent-assign@fixedfy.test", audit.Diff, StringComparison.Ordinal);

        // Lista chip-ready + detalle con el ciclo de vida.
        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, IncidentsPath), adminToken));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var item = JsonDocument.Parse(await list.Content.ReadAsStringAsync())
            .RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(agentId, item.GetProperty("assigned-to").GetGuid());
        Assert.Equal("agent-assign@fixedfy.test", item.GetProperty("assigned-to-email").GetString());

        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        var detailBody = JsonDocument.Parse(await detail.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(agentId, detailBody.GetProperty("assigned-to").GetGuid());
        Assert.NotNull(detailBody.GetProperty("assigned-at").GetString());
    }

    /// <summary>US-2: self-assignment de un Agent (permitido por D2/US-2) con 200.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_AgentSelfAssignment_Returns200WithSelfAsAssignee(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentId, agentToken) = await InviteMemberAsync(client, adminToken, "agent-self@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Autoasignación", "Descripción.", categoryId, priorityId);

        using var response = await AssignAsync(client, agentToken, incidentId, $$"""{"assignee-id":"{{agentId}}"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(agentId, JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("assigned-to").GetGuid());
    }

    /// <summary>US-2/D7: sobre una incidencia YA asignada, la asignación manual y la auto
    /// devuelven 409 <c>AlreadyAssigned</c> (el 409 precede determinista al 422) sin reasignar.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_AlreadyAssigned_Returns409ForManualAndAuto(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentId, _) = await InviteMemberAsync(client, adminToken, "agent-taken@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Ya asignada", "Descripción.", categoryId, priorityId);

        using var first = await AssignAsync(client, adminToken, incidentId, $$"""{"assignee-id":"{{agentId}}"}""");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var manualAgain = await AssignAsync(client, adminToken, incidentId, $$"""{"assignee-id":"{{agentId}}"}""");
        var (manualStatus, manualCode, _) = await TaxonomyTestSupport.ReadProblemAsync(manualAgain);
        Assert.Equal(HttpStatusCode.Conflict, manualStatus);
        Assert.Equal("AlreadyAssigned", manualCode);

        using var auto = await AssignAsync(client, adminToken, incidentId, """{"auto":true}""");
        var (autoStatus, autoCode, _) = await TaxonomyTestSupport.ReadProblemAsync(auto);
        Assert.Equal(HttpStatusCode.Conflict, autoStatus);
        Assert.Equal("AlreadyAssigned", autoCode);

        // D7: sin desasignación ni reasignación — el asignado original persiste.
        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.Equal(agentId, JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("assigned-to").GetGuid());
    }

    /// <summary>US-2 (uniforme, sin oráculo): assignee Reporter, inactivo, de OTRO tenant o Guid
    /// vacío → el MISMO 422 <c>InvalidAssignee</c>; sin asignación ni auditoría de éxito.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable, "Reporter")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "Reporter")]
    [InlineData("Postgres", PostgresConnectionVariable, "Deactivated")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "Deactivated")]
    [InlineData("Postgres", PostgresConnectionVariable, "ForeignTenant")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "ForeignTenant")]
    [InlineData("Postgres", PostgresConnectionVariable, "EmptyGuid")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "EmptyGuid")]
    [Trait("Requires", "docker")]
    public async Task Assign_InvalidAssigneeScenarios_ReturnUniform422WithoutOracle(
        string provider,
        string connectionVariable,
        string scenario)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Assignee inválido", "Descripción.", categoryId, priorityId);

        Guid assigneeId = scenario == "EmptyGuid" ? Guid.Empty : scenario switch
        {
            "Reporter" => (await InviteMemberAsync(client, adminToken, "reporter-assignee@fixedfy.test", "Reporter")).UserId,
            "Deactivated" => await InviteDeactivatedMemberAsync(client, adminToken, "agent-off@fixedfy.test"),
            _ => await ReadOtherTenantAdminIdAsync(client),
        };

        using var response = await AssignAsync(client, adminToken, incidentId, $$"""{"assignee-id":"{{assigneeId}}"}""");
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("InvalidAssignee", code);

        // Sin efectos: la incidencia sigue sin asignar y NO hay auditoría de éxito.
        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.True(JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.TryGetProperty("assigned-to", out var assignedTo));
        Assert.True(assignedTo.ValueKind is JsonValueKind.Null);
        Assert.Empty(await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentAssigned"));
    }

    /// <summary>US-2/D3: el round-robin rota entre los Agents activos del pool por antigüedad —
    /// dos asignaciones auto consecutivas de la misma categoría asignan a Agentes DISTINTOS y la
    /// tercera completa el ciclo (contador <c>(org, categoryId)</c>).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_AutoRoundRobin_RotatesAcrossActiveAgents(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentOneId, _) = await InviteMemberAsync(client, adminToken, "agent-pool1@fixedfy.test", "Agent");
        var (agentTwoId, _) = await InviteMemberAsync(client, adminToken, "agent-pool2@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);

        var first = await TaxonomyTestSupport.CreateIncidentAsync(client, adminToken, "Rotación 1", "Descripción.", categoryId, priorityId);
        var second = await TaxonomyTestSupport.CreateIncidentAsync(client, adminToken, "Rotación 2", "Descripción.", categoryId, priorityId);
        var third = await TaxonomyTestSupport.CreateIncidentAsync(client, adminToken, "Rotación 3", "Descripción.", categoryId, priorityId);

        using var one = await AssignAsync(client, adminToken, first, """{"auto":true}""");
        using var two = await AssignAsync(client, adminToken, second, """{"auto":true}""");
        using var three = await AssignAsync(client, adminToken, third, """{"auto":true}""");

        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal(HttpStatusCode.OK, two.StatusCode);
        Assert.Equal(HttpStatusCode.OK, three.StatusCode);

        var assigneeOne = JsonDocument.Parse(await one.Content.ReadAsStringAsync()).RootElement.GetProperty("assigned-to").GetGuid();
        var assigneeTwo = JsonDocument.Parse(await two.Content.ReadAsStringAsync()).RootElement.GetProperty("assigned-to").GetGuid();
        var assigneeThree = JsonDocument.Parse(await three.Content.ReadAsStringAsync()).RootElement.GetProperty("assigned-to").GetGuid();

        Assert.NotEqual(assigneeOne, assigneeTwo);
        Assert.Equal(
            new HashSet<Guid> { agentOneId, agentTwoId },
            new HashSet<Guid> { assigneeOne, assigneeTwo });
        Assert.Equal(assigneeOne, assigneeThree); // el ciclo completo retorna al primero del pool

        var assignments = await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentAssigned");
        Assert.Equal(3, assignments.Count);
    }

    /// <summary>US-2/D3: un tenant sin Agents activos (solo TenantAdmin) → 422
    /// <c>EmptyAgentPool</c> (el pool del round-robin es SOLO Agents).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_AutoWithoutActiveAgents_Returns422EmptyAgentPool(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-t4b-pool");
        var (categoryB, _, priorityB, _) = await SeedTaxonomyAndGetFirstActiveAsync(client, adminBToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminBToken, "Pool vacío", "Descripción.", categoryB, priorityB);

        using var response = await AssignAsync(client, adminBToken, incidentId, """{"auto":true}""");
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("EmptyAgentPool", code);
    }

    /// <summary>Gates 003 (miembro sin <c>Incident:Assign</c>): el Reporter NO asigna — 403 de la
    /// PRIMERA barrera (política), con el código genérico <c>Forbidden</c> que no revela permisos.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Assign_ReporterPermissionless_Returns403Forbidden(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var adminId = await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, reporterToken) = await InviteMemberAsync(client, adminToken, "reporter-noassign@fixedfy.test", "Reporter");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Reporter no asigna", "Descripción.", categoryId, priorityId);

        using var response = await AssignAsync(client, reporterToken, incidentId, $$"""{"assignee-id":"{{adminId}}"}""");
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("Forbidden", code);

        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.True(JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.TryGetProperty("assigned-to", out var assignedTo));
        Assert.True(assignedTo.ValueKind is JsonValueKind.Null);
    }

    /// <summary>US-2 (XOR del contrato): exactamente UNO de <c>assignee-id</c>/<c>auto</c> —
    /// ambos o ninguno → 400 <c>ValidationFailed</c>.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable, "Both")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "Both")]
    [InlineData("Postgres", PostgresConnectionVariable, "Neither")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "Neither")]
    [Trait("Requires", "docker")]
    public async Task Assign_XorViolation_Returns400ValidationFailed(
        string provider,
        string connectionVariable,
        string scenario)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var adminId = await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "XOR roto", "Descripción.", categoryId, priorityId);

        var json = scenario == "Both"
            ? $$"""{"assignee-id":"{{adminId}}","auto":true}"""
            : "{}";
        using var response = await AssignAsync(client, adminToken, incidentId, json);
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
    }

    // ------------------------------------------------------------------ US-3: comentarios

    /// <summary>US-3: comentario público del Reporter — 201 + Location
    /// <c>…/comments/{commentId}</c>, cuerpo SIN <c>author-email</c> (vive en el detalle) y el
    /// comentario visible en el detalle para el propio Reporter con el email del autor.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Comment_PublicByReporter_Returns201WithLocationAndVisibleInDetail(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (reporterId, reporterToken) = await InviteMemberAsync(client, adminToken, "reporter-comment@fixedfy.test", "Reporter");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Conversación pública", "Descripción.", categoryId, priorityId);

        using var response = await CommentAsync(client, reporterToken, incidentId, "Necesito ayuda con la impresora");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var commentId = body.GetProperty("id").GetGuid();
        Assert.EndsWith($"/api/v1/incidents/{incidentId}/comments/{commentId}", response.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(
            new[] { "id", "incident-id", "author-id", "body", "is-internal", "created-at" }
                .OrderBy(name => name, StringComparer.Ordinal),
            body.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.False(body.TryGetProperty("author-email", out _), "El 201 no expone author-email (está en el detalle).");
        Assert.Equal(reporterId, body.GetProperty("author-id").GetGuid());
        Assert.False(body.GetProperty("is-internal").GetBoolean());

        using var detail = await GetDetailAsync(client, reporterToken, incidentId);
        var comment = Assert.Single(JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("comments").EnumerateArray());
        Assert.Equal(commentId, comment.GetProperty("id").GetGuid());
        Assert.Equal("reporter-comment@fixedfy.test", comment.GetProperty("author-email").GetString());
        Assert.Equal("Necesito ayuda con la impresora", comment.GetProperty("body").GetString());
    }

    /// <summary>US-3/D9 (tests de FUGA): el comentario interno del Agent es visible para
    /// Agent/Admin en detalle y timeline, y JAMÁS para el Reporter (sin oráculo: el elemento
    /// simplemente no aparece en <c>comments</c> ni en el <c>timeline</c>; el cuerpo crudo no lo
    /// menciona).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Comment_InternalByAgent_HiddenFromReporterInDetailAndTimeline(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-internal@fixedfy.test", "Agent");
        var (_, reporterToken) = await InviteMemberAsync(client, adminToken, "reporter-leak@fixedfy.test", "Reporter");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Comentarios mixtos", "Descripción.", categoryId, priorityId);

        const string publicBody = "Respuesta pública del equipo de soporte";
        const string internalBody = "Nota interna: credenciales del proveedor rotadas";
        using var publicComment = await CommentAsync(client, agentToken, incidentId, publicBody);
        using var internalComment = await InternalCommentAsync(client, agentToken, incidentId, internalBody);
        Assert.Equal(HttpStatusCode.Created, publicComment.StatusCode);
        Assert.Equal(HttpStatusCode.Created, internalComment.StatusCode);

        // El Agent ve AMBOS en el detalle (el interno marcado, con su email de autor).
        var agentDetail = await ReadDetailBodyAsync(client, agentToken, incidentId);
        Assert.Equal(2, agentDetail.GetProperty("comments").GetArrayLength());
        var agentInternal = agentDetail.GetProperty("comments").EnumerateArray()
            .Single(comment => comment.GetProperty("is-internal").GetBoolean());
        Assert.Equal(internalBody, agentInternal.GetProperty("body").GetString());
        Assert.Equal("agent-internal@fixedfy.test", agentInternal.GetProperty("author-email").GetString());

        // El Admin también ve el interno.
        var adminDetail = await ReadDetailBodyAsync(client, adminToken, incidentId);
        Assert.Equal(2, adminDetail.GetProperty("comments").GetArrayLength());

        // FUGA 1 — detalle del Reporter: solo el público; el interno no existe (ni en crudo).
        var reporterBody = await (await GetDetailAsync(client, reporterToken, incidentId)).Content.ReadAsStringAsync();
        var reporterDetail = JsonDocument.Parse(reporterBody).RootElement;
        var reporterComments = reporterDetail.GetProperty("comments").EnumerateArray().ToList();
        Assert.Single(reporterComments);
        Assert.Equal(publicBody, reporterComments.Single().GetProperty("body").GetString());
        Assert.DoesNotContain(internalBody, reporterBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Nota interna", reporterBody, StringComparison.Ordinal);

        // FUGA 2 — timeline del Reporter: la entrada del interno NO aparece (ni su summary).
        var reporterTimeline = reporterDetail.GetProperty("timeline").EnumerateArray().ToList();
        Assert.DoesNotContain(reporterTimeline, entry => entry.GetProperty("summary").GetString() == "Comentario (interno)");
        Assert.Contains(reporterTimeline, entry => entry.GetProperty("summary").GetString() == "Comentario (público)");
        Assert.DoesNotContain("interno", reporterBody, StringComparison.Ordinal);

        // El Agent sí proyecta ambas entradas del timeline.
        var agentTimeline = agentDetail.GetProperty("timeline").EnumerateArray().ToList();
        Assert.Contains(agentTimeline, entry => entry.GetProperty("summary").GetString() == "Comentario (interno)");
        Assert.Contains(agentTimeline, entry => entry.GetProperty("summary").GetString() == "Comentario (público)");
    }

    /// <summary>US-3/D9: el Reporter NO marca interno (<c>is-internal</c> exige
    /// <c>Incident:CommentInternal</c>) → 403 <c>InternalCommentForbidden</c> sin efectos.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Comment_ReporterInternal_Returns403InternalCommentForbidden(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, reporterToken) = await InviteMemberAsync(client, adminToken, "reporter-nointernal@fixedfy.test", "Reporter");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Interno prohibido", "Descripción.", categoryId, priorityId);

        using var response = await InternalCommentAsync(client, reporterToken, incidentId, "Intento de nota interna");
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("InternalCommentForbidden", code);

        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        Assert.Equal(0, JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("comments").GetArrayLength());
    }

    /// <summary>US-3/D8: comentar una incidencia en <c>Closed</c> → 409
    /// <c>InvalidTransition</c> (el historial queda congelado; mismo código que la máquina D5).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Comment_OnClosedIncident_Returns409InvalidTransition(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-closed@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Historial congelado", "Descripción.", categoryId, priorityId);

        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "in-progress")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "resolved")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "closed")).StatusCode);

        using var response = await CommentAsync(client, agentToken, incidentId, "Comentario tardío");
        var (status, code, _) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("InvalidTransition", code);
    }

    /// <summary>US-3: forma del cuerpo — vacío, solo espacios y >5.000 tras recortar →
    /// 400 <c>ValidationFailed</c> con error por campo <c>body</c>.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable, "Empty")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "Empty")]
    [InlineData("Postgres", PostgresConnectionVariable, "Whitespace")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "Whitespace")]
    [InlineData("Postgres", PostgresConnectionVariable, "TooLong")]
    [InlineData("SqlServer", SqlServerConnectionVariable, "TooLong")]
    [Trait("Requires", "docker")]
    public async Task Comment_InvalidBody_Returns400ValidationFailed(
        string provider,
        string connectionVariable,
        string scenario)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Cuerpo inválido", "Descripción.", categoryId, priorityId);

        var body = scenario switch
        {
            "Empty" => string.Empty,
            "Whitespace" => "   ",
            _ => new string('x', 5_001),
        };

        using var response = await CommentAsync(client, adminToken, incidentId, body);
        var (status, code, problem) = await TaxonomyTestSupport.ReadProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(problem.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty("body", out _), "Falta el campo 'body' en errors.");
    }

    /// <summary>US-3/§10 (anti-PII): el diff de auditoría de comentarios NUNCA lleva el body —
    /// solo <c>commentId</c>, <c>isInternal</c> y <c>bodyLength</c>.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Comment_AuditDiffOmitsBodyAndRecordsLength(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (_, agentToken) = await InviteMemberAsync(client, adminToken, "agent-audit@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Auditoría de comentario", "Descripción.", categoryId, priorityId);

        const string sensitiveBody = "Texto sensible que jamás debe salir en el diff";
        using var response = await CommentAsync(client, agentToken, incidentId, sensitiveBody);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var audit = Assert.Single(await TaxonomyTestSupport.ReadAuditEntriesAsync(database.Factory, "IncidentCommented"));
        Assert.Equal(incidentId.ToString(), audit.EntityId);
        Assert.Contains("\"bodyLength\"", audit.Diff, StringComparison.Ordinal);
        Assert.Contains("\"isInternal\":false", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain("Texto sensible", audit.Diff, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveBody, audit.Diff, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ US-4: timeline / aislamiento

    /// <summary>US-4/D4: el timeline del detalle proyecta el AuditLog real (≤50, DESC) con
    /// actor-email por join tenant-scoped y summaries ESTRUCTURADOS (jamás el diff crudo).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Detail_TimelineProjectsAuditLogDescWithStructuredSummaries(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (agentId, agentToken) = await InviteMemberAsync(client, adminToken, "agent-timeline@fixedfy.test", "Agent");
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        var incidentId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Historial completo", "Descripción.", categoryId, priorityId);

        // Actividad real: transición (Agent), asignación (Admin), comentario público e interno (Agent).
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, agentToken, incidentId, "in-progress")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(client, adminToken, incidentId, $$"""{"assignee-id":"{{agentId}}"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CommentAsync(client, agentToken, incidentId, "Comentario público")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await InternalCommentAsync(client, agentToken, incidentId, "Comentario interno")).StatusCode);

        using var detail = await GetDetailAsync(client, adminToken, incidentId);
        var timeline = JsonDocument.Parse(await detail.Content.ReadAsStringAsync())
            .RootElement.GetProperty("timeline").EnumerateArray().ToList();

        Assert.True(timeline.Count <= 50, "El timeline es una ventana de ≤50 entradas.");
        Assert.Equal(5, timeline.Count); // Created + StateChanged + Assigned + 2 Commented

        // DESC por OccurredAt (no creciente).
        var timestamps = timeline.Select(entry => entry.GetProperty("at").GetDateTimeOffset()).ToList();
        Assert.Equal(timestamps.OrderByDescending(at => at), timestamps);

        var summariesByAction = timeline.ToLookup(
            entry => entry.GetProperty("action").GetString()!,
            entry => entry.GetProperty("summary").GetString()!);
        Assert.Equal(["Creada"], summariesByAction["IncidentCreated"].ToArray());
        Assert.Equal(["Open → InProgress"], summariesByAction["IncidentStateChanged"].ToArray());
        Assert.Equal([$"Asignada a agent-timeline@fixedfy.test"], summariesByAction["IncidentAssigned"].ToArray());
        Assert.Equal(
            new HashSet<string> { "Comentario (público)", "Comentario (interno)" },
            summariesByAction["IncidentCommented"].ToHashSet());

        // Actor-email resuelto por join del propio tenant.
        var created = timeline.Single(entry => entry.GetProperty("action").GetString() == "IncidentCreated");
        Assert.Equal(AdminEmail, created.GetProperty("actor-email").GetString());
        var transition = timeline.Single(entry => entry.GetProperty("action").GetString() == "IncidentStateChanged");
        Assert.Equal("agent-timeline@fixedfy.test", transition.GetProperty("actor-email").GetString());

        // Jamás el diff crudo: ningún summary expone JSON (llaves o comillas).
        Assert.All(timeline, entry =>
        {
            var summary = entry.GetProperty("summary").GetString()!;
            Assert.DoesNotContain('{', summary);
            Assert.DoesNotContain('"', summary);
        });
    }

    /// <summary>Aislamiento (AGENTS §15/US-1…US-4): el miembro de A obtiene el MISMO 404
    /// uniforme en los 4 endpoints de mutación/lectura con el id de B, y la lista de A jamás
    /// contiene incidencias de B (ni en el cuerpo ni en <c>X-Total-Count</c>).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Lifecycle_IsolationAcrossFiveEndpoints_TenantANeverSeesTenantB(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var adminToken = await LoginForTokenAsync(client, AdminEmail, Password);
        var (categoryId, priorityId) = await SeedTaxonomyAsync(client, adminToken);
        await TaxonomyTestSupport.CreateIncidentAsync(client, adminToken, "Incidente de A", "Solo de A.", categoryId, priorityId);

        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, "otra-org-t4b-isolation");
        var (categoryB, _, priorityB, _) = await SeedTaxonomyAndGetFirstActiveAsync(client, adminBToken);
        var foreignId = await TaxonomyTestSupport.CreateIncidentAsync(
            client, adminBToken, "Incidente de B", "Solo de B.", categoryB, priorityB);

        // Lista: A solo ve lo suyo.
        using var list = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, IncidentsPath), adminToken));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("1", Assert.Single(list.Headers.GetValues("X-Total-Count")));
        var listBody = await list.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Incidente de B", listBody, StringComparison.Ordinal);

        // Los 4 endpoints de mutación/lectura: 404 uniforme ≡ desconocido (sin oráculo).
        using var crossDetail = await GetDetailAsync(client, adminToken, foreignId);
        using var unknownDetail = await GetDetailAsync(client, adminToken, Guid.NewGuid());
        var (crossDetailStatus, crossDetailCode, crossDetailProblem) = await TaxonomyTestSupport.ReadProblemAsync(crossDetail);
        var (unknownDetailStatus, unknownDetailCode, unknownDetailProblem) = await TaxonomyTestSupport.ReadProblemAsync(unknownDetail);
        Assert.Equal(HttpStatusCode.NotFound, crossDetailStatus);
        Assert.Equal(unknownDetailCode, crossDetailCode);
        Assert.Equal(unknownDetailProblem.GetProperty("detail").GetString(), crossDetailProblem.GetProperty("detail").GetString());

        using var crossTransition = await TransitionAsync(client, adminToken, foreignId, "in-progress");
        using var unknownTransition = await TransitionAsync(client, adminToken, Guid.NewGuid(), "in-progress");
        var crossTransitionCode = (await TaxonomyTestSupport.ReadProblemAsync(crossTransition)).Code;
        var unknownTransitionCode = (await TaxonomyTestSupport.ReadProblemAsync(unknownTransition)).Code;
        Assert.Equal(HttpStatusCode.NotFound, crossTransition.StatusCode);
        Assert.Equal(unknownTransitionCode, crossTransitionCode);

        using var crossAssign = await AssignAsync(client, adminToken, foreignId, $$"""{"assignee-id":"{{await ReadActorIdAsync(database, AdminEmail)}}"}""");
        using var unknownAssign = await AssignAsync(client, adminToken, Guid.NewGuid(), """{"auto":true}""");
        var crossAssignCode = (await TaxonomyTestSupport.ReadProblemAsync(crossAssign)).Code;
        var unknownAssignCode = (await TaxonomyTestSupport.ReadProblemAsync(unknownAssign)).Code;
        Assert.Equal(HttpStatusCode.NotFound, crossAssign.StatusCode);
        Assert.Equal(unknownAssignCode, crossAssignCode);

        using var crossComment = await CommentAsync(client, adminToken, foreignId, "Comentario cruzado");
        using var unknownComment = await CommentAsync(client, adminToken, Guid.NewGuid(), "Comentario cruzado");
        var crossCommentCode = (await TaxonomyTestSupport.ReadProblemAsync(crossComment)).Code;
        var unknownCommentCode = (await TaxonomyTestSupport.ReadProblemAsync(unknownComment)).Code;
        Assert.Equal(HttpStatusCode.NotFound, crossComment.StatusCode);
        Assert.Equal(unknownCommentCode, crossCommentCode);

        Assert.Equal("IncidentNotFound", crossDetailCode);
        Assert.Equal("IncidentNotFound", crossTransitionCode);
        Assert.Equal("IncidentNotFound", crossAssignCode);
        Assert.Equal("IncidentNotFound", crossCommentCode);
        Assert.DoesNotContain(foreignId.ToString(), await crossDetail.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ gates heredados

    /// <summary>Gates: SIN token, los 5 endpoints del ciclo de vida responden 401 (challenge de
    /// 002 intacto, contrato de la spec §5).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task LifecycleEndpoints_WithoutToken_Return401(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await SeedAdminAsync(database, AdminEmail, TenantA);
        var client = database.Factory.CreateClient(CookieLessClient);
        var incidentId = Guid.NewGuid();

        using var list = await client.GetAsync(IncidentsPath);
        using var detail = await client.GetAsync($"{IncidentsPath}/{incidentId}");
        using var transition = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{IncidentsPath}/{incidentId}/transition")
        {
            Content = new StringContent("""{"to":"open"}""", Encoding.UTF8, "application/json"),
        });
        using var assign = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{IncidentsPath}/{incidentId}/assign")
        {
            Content = new StringContent("""{"auto":true}""", Encoding.UTF8, "application/json"),
        });
        using var comment = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{IncidentsPath}/{incidentId}/comments")
        {
            Content = new StringContent("""{"body":"Anónimo"}""", Encoding.UTF8, "application/json"),
        });

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, detail.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, transition.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, assign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, comment.StatusCode);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Guid> SeedAdminAsync(DualDatabase database, string email, Guid tenantId)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<FixedfyDbContext>();
        var hasher = services.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
        var clock = services.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash(hasher.Hash(Password)),
            clock).Value;

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var organization = await db.Organizations
            .Include(organization => organization.Memberships)
            .FirstOrDefaultAsync(organization => organization.Id == OrganizationId.From(tenantId));

        if (organization is null)
        {
            organization = Organization.Provision(
                "Seed Tenant", $"tenant-{tenantId.ToString("N")[..8]}", null, clock).Value;
            db.Organizations.Add(organization);
        }

        var addResult = organization.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, clock);
        Assert.True(addResult.IsSuccess, addResult.Error.Description);
        await db.SaveChangesAsync();

        return user.Id.Value;
    }

    /// <summary>Invita un miembro POR LA API (admin) con el rol indicado, lo activa y completa el
    /// primer cambio de contraseña: devuelve SU id (para asignaciones/auditoría) y su token.</summary>
    private static async Task<(Guid UserId, string AccessToken)> InviteMemberAsync(
        HttpClient client,
        string adminToken,
        string email,
        string role)
    {
        using var invite = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/users")
            {
                Content = new StringContent(
                    $$"""{"email":{{TaxonomyTestSupport.Json(email)}},"role":{{TaxonomyTestSupport.Json(role)}},"initial-password":{{TaxonomyTestSupport.Json(TemporalPassword)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var memberId = JsonDocument.Parse(await invite.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var activate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{memberId}")
            {
                Content = new StringContent("""{"status":"active"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var (firstToken, _) = await TaxonomyTestSupport.LoginDetailedAsync(client, email, TemporalPassword);
        using var complete = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/me/change-password")
            {
                Content = new StringContent(
                    $$"""{"current-password":{{TaxonomyTestSupport.Json(TemporalPassword)}},"new-password":{{TaxonomyTestSupport.Json(MemberPassword)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, firstToken));
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);

        return (memberId, await LoginForTokenAsync(client, email, MemberPassword));
    }

    /// <summary>Miembro INACTIVO para el 422 uniforme: invitado, activado y DESACTIVADO por la
    /// API (Active ⇄ Deactivated de 003). Devuelve su id (no necesita sesión).</summary>
    private static async Task<Guid> InviteDeactivatedMemberAsync(HttpClient client, string adminToken, string email)
    {
        using var invite = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/users")
            {
                Content = new StringContent(
                    $$"""{"email":{{TaxonomyTestSupport.Json(email)}},"role":"Agent","initial-password":{{TaxonomyTestSupport.Json(TemporalPassword)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var memberId = JsonDocument.Parse(await invite.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using var activate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{memberId}")
            {
                Content = new StringContent("""{"status":"active"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        using var deactivate = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{memberId}")
            {
                Content = new StringContent("""{"status":"deactivated"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        return memberId;
    }

    /// <summary>Id del admin de UNA organización ajena real (creada por provisioning y leída por
    /// su propio directorio) — assignee cross-tenant para el 422 uniforme.</summary>
    private static async Task<Guid> ReadOtherTenantAdminIdAsync(HttpClient client)
    {
        var (_, adminBToken) = await TaxonomyTestSupport.ProvisionOtherTenantAsync(client, $"otra-org-assignee-{Guid.NewGuid():N}");
        using var users = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/users"), adminBToken));
        Assert.Equal(HttpStatusCode.OK, users.StatusCode);
        return JsonDocument.Parse(await users.Content.ReadAsStringAsync())
            .RootElement.EnumerateArray().Single().GetProperty("id").GetGuid();
    }

    private static async Task<Guid> ReadActorIdAsync(DualDatabase database, string email)
    {
        await using var scope = database.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        // El VO Email no es traducible en la consulta (patrón del repo): materializar y comparar
        // en memoria — la tabla de usuarios de una BD de prueba es mínima.
        var users = await db.Users.AsNoTracking().ToListAsync();
        return Assert.Single(users, user => user.Email.Value == email).Id.Value;
    }

    private static async Task<string> LoginForTokenAsync(HttpClient client, string email, string password)
    {
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = new StringContent(
                $$"""{"email":{{TaxonomyTestSupport.Json(email)}},"password":{{TaxonomyTestSupport.Json(password)}}}""",
                Encoding.UTF8,
                "application/json"),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("access-token").GetString()!;
    }

    /// <summary>Semilla perezosa D3 de la taxonomía del tenant (GET de ambos recursos).</summary>
    private static async Task<(Guid CategoryId, Guid PriorityId)> SeedTaxonomyAsync(HttpClient client, string token)
    {
        using var categories = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories"), token));
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);
        var categoryId = JsonDocument.Parse(await categories.Content.ReadAsStringAsync())
            .RootElement[0].GetProperty("id").GetGuid();

        using var priorities = await client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/priorities"), token));
        Assert.Equal(HttpStatusCode.OK, priorities.StatusCode);
        var priorityId = JsonDocument.Parse(await priorities.Content.ReadAsStringAsync())
            .RootElement[0].GetProperty("id").GetGuid();

        return (categoryId, priorityId);
    }

    /// <summary>Para tenants provisionados por API: la taxonomía puede venir semillada o vacía
    /// según la semilla D3 — usa el soporte compartido que garantiza ≥1 entrada activa.</summary>
    private static Task<(Guid CategoryId, string CategoryName, Guid PriorityId, string PriorityName)>
        SeedTaxonomyAndGetFirstActiveAsync(HttpClient client, string token) =>
        TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, token);

    private static Task<HttpResponseMessage> TransitionAsync(HttpClient client, string token, Guid incidentId, string to) =>
        PostJsonAsync(client, token, $"{IncidentsPath}/{incidentId}/transition", $$"""{"to":{{TaxonomyTestSupport.Json(to)}}}""");

    private static Task<HttpResponseMessage> AssignAsync(HttpClient client, string token, Guid incidentId, string json) =>
        PostJsonAsync(client, token, $"{IncidentsPath}/{incidentId}/assign", json);

    private static Task<HttpResponseMessage> CommentAsync(HttpClient client, string token, Guid incidentId, string body) =>
        PostJsonAsync(client, token, $"{IncidentsPath}/{incidentId}/comments", $$"""{"body":{{TaxonomyTestSupport.Json(body)}}}""");

    private static Task<HttpResponseMessage> InternalCommentAsync(HttpClient client, string token, Guid incidentId, string body) =>
        PostJsonAsync(client, token, $"{IncidentsPath}/{incidentId}/comments", $$"""{"body":{{TaxonomyTestSupport.Json(body)}},"is-internal":true}""");

    private static Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string token, string path, string json) =>
        client.SendAsync(TaxonomyTestSupport.Authenticated(new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }, token));

    private static Task<HttpResponseMessage> GetDetailAsync(HttpClient client, string token, Guid incidentId) =>
        client.SendAsync(TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{IncidentsPath}/{incidentId}"), token));

    private static async Task<JsonElement> ReadDetailBodyAsync(HttpClient client, string token, Guid incidentId)
    {
        using var detail = await GetDetailAsync(client, token, incidentId);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        return JsonDocument.Parse(await detail.Content.ReadAsStringAsync()).RootElement.Clone();
    }
}
