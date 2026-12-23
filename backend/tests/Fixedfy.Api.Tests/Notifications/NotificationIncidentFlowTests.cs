using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Notifications;

/// <summary>
/// US-1 (spec 009) por la SUPERFICIE HTTP REAL: el evento <c>IncidentAssigned</c> publicado tras
/// commit (MediatR in-proceso, patrón ya ejercitado por los tests de 007/008) crea la
/// notificación in-app del asignado, que es VISIBLE en SU feed (creación + asignación por los
/// endpoints de 006/007). El actor causal (el admin que asigna) NO la recibe (US-2: excluido el
/// actor). Sin SMTP en el host de pruebas: la fila email (Pending) no altera el feed (solo
/// InApp, decisión T1).
/// </summary>
public sealed class NotificationIncidentFlowTests
{
    /// <summary>US-1: asignación manual → el asignado ve 1 notificación in-app
    /// <c>incident-assigned</c> del incidente exacto; el actor causal no ve nada.</summary>
    [Fact]
    public async Task AssignIncidentViaHttp_AssignedAgentReceivesInAppNotificationInOwnFeed()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, incidentId) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        // Feed del ASIGNADO: exactamente la notificación del incidente asignado.
        var agentFeed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
        var item = Assert.Single(agentFeed.GetProperty("items").EnumerateArray());
        Assert.Equal("incident-assigned", item.GetProperty("type").GetString());
        Assert.Equal(incidentId, item.GetProperty("incident-id").GetGuid());
        Assert.Equal("in-app", item.GetProperty("channel").GetString());
        Assert.Equal("sent", item.GetProperty("status").GetString());

        using var agentCount = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}/unread-count"), agentToken));
        Assert.Equal(1, JsonDocument.Parse(await agentCount.Content.ReadAsStringAsync())
            .RootElement.GetProperty("count").GetInt32());

        // El ACTOR CAUSAL (el admin que asigna) no recibe notificación (US-2: excluido el actor).
        var adminFeed = await NotificationTestSupport.GetFeedAsync(client, adminToken);
        Assert.Empty(adminFeed.GetProperty("items").EnumerateArray());
    }

    /// <summary>US-2: la transición a <c>resolved</c> notifica a creador y asignado (excluido el
    /// actor): el creador era el admin (actor) y el asignado el Agent — el Agent acumula 2
    /// (assigned + resolved); el admin queda en 0.</summary>
    [Fact]
    public async Task ResolveIncidentViaHttp_CreatorAndAssigneeAreNotifiedExcludingActor()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, incidentId) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var transition = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{Ticketing.TaxonomyTestSupport.IncidentsPath}/{incidentId}/transition")
            {
                Content = new StringContent("""{"to":"in-progress"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, transition.StatusCode);

        using var resolve = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{Ticketing.TaxonomyTestSupport.IncidentsPath}/{incidentId}/transition")
            {
                Content = new StringContent("""{"to":"resolved"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);

        // Creador = admin (actor de la transición, excluido); asignado = Agent (recibidor).
        var agentFeed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
        var types = agentFeed.GetProperty("items").EnumerateArray()
            .Select(entry => entry.GetProperty("type").GetString()!)
            .ToList();
        Assert.Equal(new[] { "incident-state-resolved", "incident-assigned" }, types); // OccurredAt DESC

        using var agentCount = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}/unread-count"), agentToken));
        Assert.Equal(2, JsonDocument.Parse(await agentCount.Content.ReadAsStringAsync())
            .RootElement.GetProperty("count").GetInt32());

        var adminFeed = await NotificationTestSupport.GetFeedAsync(client, adminToken);
        Assert.Empty(adminFeed.GetProperty("items").EnumerateArray());
    }
}
