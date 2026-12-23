using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Notifications;

/// <summary>
/// Soporte de los tests de integración de NOTIFICACIONES (spec 009, US-1…US-5; tarea T3): host
/// REAL con SQLite en archivo temporal (mismo patrón de <c>TaxonomyTestSupport</c>, que REUSA
/// para seeding/login/provisión/lectura de ProblemDetails — sin duplicar). Flujo de eventos REAL
/// por HTTP: invitación de un Agent + creación de incidencia + ASIGNACIÓN por el endpoint de 007
/// → el evento <c>IncidentAssigned</c> se publica tras commit (MediatR in-proceso) y los
/// handlers de Application.Notification crean las filas in-app/email. SMTP siempre deshabilitado
/// en el host de pruebas (override del factory: tick del job Skipped, sin envíos de fondo).
/// </summary>
internal static class NotificationTestSupport
{
    public const string NotificationsPath = "/api/v1/notifications";
    public const string AgentEmail = "agent@fixedfy.test";

    /// <summary>
    /// Flujo REAL US-1: admin + taxonomía sembrada + Agent invitado/activado por la API +
    /// incidencia creada por el admin + ASIGNACIÓN manual por HTTP al Agent. Devuelve los tokens
    /// y el id de la incidencia; el Agent queda con EXACTAMENTE una notificación in-app
    /// (<c>IncidentAssigned</c>, nace Sent; el admin queda con cero — US-2: excluido el actor).
    /// </summary>
    public static async Task<(Guid AdminUserId, string AdminToken, Guid AgentId, string AgentToken, Guid IncidentId)>
        SeedAdminAndAssignedIncidentAsync(FixedfyApiFactory factory)
    {
        var adminUserId = await Ticketing.TaxonomyTestSupport.SeedAdminAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);
        var adminToken = await Ticketing.TaxonomyTestSupport.LoginForTokenAsync(
            client, Ticketing.TaxonomyTestSupport.AdminEmail, Ticketing.TaxonomyTestSupport.Password);

        var (categoryId, _, priorityId, _) =
            await Ticketing.TaxonomyTestSupport.SeedTaxonomyAndGetFirstActiveAsync(client, adminToken);
        var agentToken = await Ticketing.TaxonomyTestSupport.InviteActivateAndLoginAsync(
            factory, client, adminToken, AgentEmail, "Agent");
        var agentId = await GetUserIdByEmailAsync(factory, AgentEmail);

        var incidentId = await Ticketing.TaxonomyTestSupport.CreateIncidentAsync(
            client, adminToken, "Printer jammed at reception",
            "The device does not print since yesterday morning.", categoryId, priorityId);

        using var assign = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Post, $"{Ticketing.TaxonomyTestSupport.IncidentsPath}/{incidentId}/assign")
            {
                Content = new StringContent($$"""{"assignee-id":"{{agentId}}"}""", Encoding.UTF8, "application/json"),
            }, adminToken));
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        return (adminUserId, adminToken, agentId, agentToken, incidentId);
    }

    /// <summary>Id del usuario por email (consulta de soporte, fuera de request — sin tenant en el
    /// contexto DI ⇒ materialización en memoria antes de filtrar; Users no lleva filtro global).</summary>
    public static async Task<Guid> GetUserIdByEmailAsync(FixedfyApiFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var users = await db.Users.AsNoTracking().ToListAsync();
        return users.Single(user => user.Email.Value == email).Id.Value;
    }

    /// <summary>Idioma persistido del usuario (verificación de PATCH: la lectura va directa a BD).</summary>
    public static async Task<string> GetPreferredLanguageAsync(FixedfyApiFactory factory, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var users = await db.Users.AsNoTracking().ToListAsync();
        return users.Single(user => user.Id.Value == userId).PreferredLanguage;
    }

    public static async Task<JsonElement> GetFeedAsync(HttpClient client, string token, string? query = null)
    {
        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Get, NotificationsPath + (query ?? string.Empty)), token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    public static async Task<(HttpStatusCode Status, string? Code, JsonElement Body)> ReadProblemAsync(
        HttpResponseMessage response)
        => await Ticketing.TaxonomyTestSupport.ReadProblemAsync(response);
}
