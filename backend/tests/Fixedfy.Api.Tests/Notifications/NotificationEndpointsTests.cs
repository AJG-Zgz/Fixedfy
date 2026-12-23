using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Notifications;

/// <summary>
/// Integración del FEED de notificaciones sobre el host REAL (spec 009, US-4/US-5; tarea T3):
/// paginación kebab con <c>X-Total-Count</c>, filtro unread tri-estado, contador del badge,
/// marca de lectura IDEMPOTENTE (204 dos veces) y aislamiento CROSS-USER y CROSS-TENANT con 404
/// UNIFORME (inexistente ≡ ajena ≡ de otro tenant — sin oráculo). El flujo de eventos es REAL
/// (crear + asignar por los endpoints de 006/007: el evento <c>IncidentAssigned</c> publicado
/// tras commit alimenta el feed). Dual-BD en las suites de T5/CI.
/// </summary>
public sealed class NotificationEndpointsTests
{
    [Fact]
    public async Task List_AfterRealAssignmentViaHttp_ReturnsFeedWithExactKebabFieldsAndTotalCount()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, NotificationTestSupport.NotificationsPath), agentToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("1", response.Headers.TryGetValues("X-Total-Count", out var total) ? total.Single() : null);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());

        // Campos EXACTOS del contrato §4 (kebab-case; type/channel/status como strings kebab del
        // enum de Domain; sin title — T1 decidió payload mínimo sin PII).
        Assert.Equal(
            new[] { "id", "type", "channel", "incident-id", "reference", "status", "read-at", "occurred-at" }
                .OrderBy(name => name, StringComparer.Ordinal),
            item.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("incident-assigned", item.GetProperty("type").GetString());
        Assert.Equal("in-app", item.GetProperty("channel").GetString());
        Assert.Equal("sent", item.GetProperty("status").GetString());
        Assert.False(item.GetProperty("incident-id").ValueKind is JsonValueKind.Null);
        Assert.True(item.GetProperty("reference").ValueKind is JsonValueKind.Null); // Assigned no lleva reference (solo Created)
        Assert.True(item.GetProperty("read-at").ValueKind is JsonValueKind.Null);   // no leída → badge
        Assert.False(item.GetProperty("occurred-at").GetString() is null);
    }

    /// <summary>US-2: el actor causal (el admin que asigna) queda EXCLUIDO; el asignado recibe.</summary>
    [Fact]
    public async Task List_ActorCausalOfAssignment_HasEmptyFeed()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, _, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var body = await NotificationTestSupport.GetFeedAsync(client, adminToken);

        Assert.Empty(body.GetProperty("items").EnumerateArray());
        using var count = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}/unread-count"), adminToken));
        Assert.Equal("0", JsonDocument.Parse(await count.Content.ReadAsStringAsync())
            .RootElement.GetProperty("count").GetRawText());
    }

    /// <summary>US-4: paginación — page/pageSize recortan la página y X-Total-Count sigue dando
    /// el total del MISMO filtro (aquí: sin filtro unread, feed del asignado con 1 ítem).</summary>
    [Fact]
    public async Task List_Pagination_ReturnsRequestedSliceWithExactTotal()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, _, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var firstPage = await NotificationTestSupport.GetFeedAsync(client, agentToken, "?page=1&pageSize=1");
        Assert.Equal(1, firstPage.GetProperty("page").GetInt32());
        Assert.Equal(1, firstPage.GetProperty("page-size").GetInt32());
        Assert.Single(firstPage.GetProperty("items").EnumerateArray());
        using var first = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}?page=1&pageSize=1"), agentToken));
        Assert.Equal("1", first.Headers.TryGetValues("X-Total-Count", out var total) ? total.Single() : null);

        // Página fuera de rango: slice vacío con el MISMO total (sin cambiar la cabecera).
        using var second = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}?page=2&pageSize=1"), agentToken));
        Assert.Equal("1", second.Headers.TryGetValues("X-Total-Count", out var sameTotal) ? sameTotal.Single() : null);
        Assert.Empty(JsonDocument.Parse(await second.Content.ReadAsStringAsync())
            .RootElement.GetProperty("items").EnumerateArray());
    }

    /// <summary>US-4: filtro tri-estado — ausente = TODO el feed; true = solo no leídas;
    /// false = explícitamente todo.</summary>
    [Fact]
    public async Task List_UnreadFilter_TriStateReflectsReadMark()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var feed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
        var notificationId = feed.GetProperty("items")[0].GetProperty("id").GetGuid();

        // true → la no leída aparece; total del MISMO filtro.
        using var unread = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}?unread=true"), agentToken));
        Assert.Equal("1", unread.Headers.TryGetValues("X-Total-Count", out var before) ? before.Single() : null);
        Assert.Single(JsonDocument.Parse(await unread.Content.ReadAsStringAsync()).RootElement.GetProperty("items").EnumerateArray());

        // Marca de lectura (204)…
        using var read = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{NotificationTestSupport.NotificationsPath}/{notificationId}/read"), agentToken));
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);

        // …true → 0 (badge baja); false y ausente → el ítem sigue en el feed con read-at.
        var afterUnread = await NotificationTestSupport.GetFeedAsync(client, agentToken, "?unread=true");
        Assert.Empty(afterUnread.GetProperty("items").EnumerateArray());
        using var unreadAfter = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}?unread=true"), agentToken));
        Assert.Equal("0", unreadAfter.Headers.TryGetValues("X-Total-Count", out var after) ? after.Single() : null);

        var allAfter = await NotificationTestSupport.GetFeedAsync(client, agentToken, "?unread=false");
        var marked = Assert.Single(allAfter.GetProperty("items").EnumerateArray());
        Assert.False(marked.GetProperty("read-at").ValueKind is JsonValueKind.Null);
        Assert.Equal("sent", marked.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("?unread=maybe", "unread")]
    [InlineData("?pageSize=101", "page-size")]
    [InlineData("?pageSize=0", "page-size")]
    [InlineData("?page=0", "page")]
    public async Task List_InvalidQuery_Returns400ValidationFailedWithKebabField(string query, string expectedField)
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, NotificationTestSupport.NotificationsPath + query), agentToken));

        var (status, code, body) = await NotificationTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(body.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty(expectedField, out _), $"Falta '{expectedField}' en errors.");
    }

    /// <summary>US-4: contador del badge — 1 sin leer, 0 tras la marca (203 → 204).</summary>
    [Fact]
    public async Task UnreadCount_DecreasesAfterMarkRead()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var feed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
        var notificationId = feed.GetProperty("items")[0].GetProperty("id").GetGuid();

        using var before = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}/unread-count"), agentToken));
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.Equal(1, JsonDocument.Parse(await before.Content.ReadAsStringAsync()).RootElement.GetProperty("count").GetInt32());

        using var read = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{NotificationTestSupport.NotificationsPath}/{notificationId}/read"), agentToken));
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);

        using var after = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}/unread-count"), agentToken));
        Assert.Equal(0, JsonDocument.Parse(await after.Content.ReadAsStringAsync()).RootElement.GetProperty("count").GetInt32());
    }

    /// <summary>Spec §4: la marca de lectura es IDEMPOTENTE — la SEGUNDA llamada también 204
    /// ("ya leída → 204"; regla en Domain, sin mutación).</summary>
    [Fact]
    public async Task Read_SecondCallOnAlreadyRead_Returns204Again()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var feed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
        var notificationId = feed.GetProperty("items")[0].GetProperty("id").GetGuid();

        using var first = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{NotificationTestSupport.NotificationsPath}/{notificationId}/read"), agentToken));
        using var second = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{NotificationTestSupport.NotificationsPath}/{notificationId}/read"), agentToken));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);

        // Y el estado sigue coherente: unread 0, la fila conserva su marca única.
        var after = await NotificationTestSupport.GetFeedAsync(client, agentToken, "?unread=true");
        Assert.Empty(after.GetProperty("items").EnumerateArray());
    }

    /// <summary>US-4/US-5: 404 UNIFORME — ajena (otro usuario del MISMO tenant), inexistente y
    /// cross-tenant devuelven el MISMO estado y el MISMO código (sin oráculo).</summary>
    [Theory]
    [InlineData("OtherUserSameTenant")]
    [InlineData("OtherTenant")]
    [InlineData("Unknown")]
    public async Task Read_ForeignOrMissingNotification_ReturnsIdentical404WithoutOracle(string scenario)
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, _, agentToken, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        Guid notificationId;
        string requesterToken;
        if (scenario == "OtherUserSameTenant")
        {
            var feed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
            notificationId = feed.GetProperty("items")[0].GetProperty("id").GetGuid();
            requesterToken = adminToken; // el admin (actor causal) NO tiene esa notificación
        }
        else if (scenario == "OtherTenant")
        {
            var feed = await NotificationTestSupport.GetFeedAsync(client, agentToken);
            notificationId = feed.GetProperty("items")[0].GetProperty("id").GetGuid();
            (_, requesterToken) = await Ticketing.TaxonomyTestSupport.ProvisionOtherTenantAsync(
                client, "otra-org-notif-read");
        }
        else
        {
            notificationId = Guid.NewGuid();
            requesterToken = agentToken;
        }

        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{NotificationTestSupport.NotificationsPath}/{notificationId}/read"), requesterToken));

        var (status, code, _) = await NotificationTestSupport.ReadProblemAsync(response);

        // El MISMO 404 + NotificationNotFound en los TRES escenarios (inexistente ≡ ajena ≡
        // cross-tenant): sin oráculo de existencia cross-tenant ni cross-user.
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("NotificationNotFound", code);
    }

    /// <summary>US-5: el feed del tenant A jamás muestra notificaciones de B (filtro global +
    /// ownership): el admin del tenant B ve un feed VACÍO y contador 0 con los ids de A por BD.</summary>
    [Fact]
    public async Task List_CrossTenantUser_SeesNothingFromOtherTenant()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, _, _, _, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var (_, adminBToken) = await Ticketing.TaxonomyTestSupport.ProvisionOtherTenantAsync(
            client, "otra-org-notif-feed");

        var body = await NotificationTestSupport.GetFeedAsync(client, adminBToken);
        Assert.Empty(body.GetProperty("items").EnumerateArray());
        using var count = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, $"{NotificationTestSupport.NotificationsPath}/unread-count"), adminBToken));
        Assert.Equal(0, JsonDocument.Parse(await count.Content.ReadAsStringAsync()).RootElement.GetProperty("count").GetInt32());
    }

    /// <summary>Contrato 401: sin token, los tres endpoints responden challenge (patrón de los
    /// demás grupos autenticados).</summary>
    [Theory]
    [InlineData("GET /api/v1/notifications")]
    [InlineData("GET /api/v1/notifications/unread-count")]
    [InlineData("POST /api/v1/notifications/{id}/read")]
    public async Task NotificationEndpoints_WithoutToken_Return401(string endpoint)
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        var path = endpoint switch
        {
            "GET /api/v1/notifications" => NotificationTestSupport.NotificationsPath,
            "GET /api/v1/notifications/unread-count" => $"{NotificationTestSupport.NotificationsPath}/unread-count",
            _ => $"{NotificationTestSupport.NotificationsPath}/{Guid.NewGuid()}/read",
        };

        using var response = await client.SendAsync(new HttpRequestMessage(
            endpoint.StartsWith("GET", StringComparison.Ordinal) ? HttpMethod.Get : HttpMethod.Post, path));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
