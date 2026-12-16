using System.Net;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Tests.Identity;

/// <summary>
/// Tarea BE-05/T6 (spec 004): carreras de CONCURRENCIA del verify (H-06/S-05) sobre el host REAL
/// con SQLite en archivo, patrón de <see cref="TwoFactorEndpointsTests"/> (dos peticiones HTTP
/// reales en paralelo con <c>Task.WhenAll</c>). Las mismas carreras se confirman contra motores
/// reales en <see cref="TwoFactorNegativeDualDatabaseTests"/>.
/// </summary>
/// <remarks>
/// H-06: dos verify que FALLAN en paralelo sobre el mismo challenge no pueden perder el
/// incremento de <c>FailedCount</c> (token de concurrencia de DB-01 + reintento H-06 del handler);
/// con 5 fallos totales el challenge SIEMPRE queda bloqueado. S-05: dos verify en paralelo con el
/// MISMO recovery code no usado emiten EXACTAMENTE una sesión (el perdedor cae en la escritura
/// condicional <c>WHERE UsedAt IS NULL</c> / challenge consumido → 401 uniforme).
/// </remarks>
public sealed class TwoFactorConcurrencyNegativeTests
{
    private const string VerifyPath = "/api/v1/auth/2fa/verify";

    [Fact]
    public async Task Verify_ConcurrentWrongCodes_NeverLosesFailures_AndFifthSerialFailureLocks()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        await TwoFactorTestSupport.SeedUserAsync(factory);
        await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        // DOS verify PARALELOS con códigos erróneos sobre el MISMO challenge (H-06).
        var first = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"000001"}"""));
        var second = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"000002"}"""));
        await Task.WhenAll(first, second);

        using (var firstResponse = first.Result)
        using (var secondResponse = second.Result)
        {
            // Ninguna petición de la carrera puede romper el host (jamás 5xx).
            Assert.True((int)firstResponse.StatusCode < 500, $"5xx en la carrera: {(int)firstResponse.StatusCode}");
            Assert.True((int)secondResponse.StatusCode < 500, $"5xx en la carrera: {(int)secondResponse.StatusCode}");

            var (firstStatus, firstCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(firstResponse);
            var (secondStatus, secondCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(secondResponse);

            Assert.Equal(HttpStatusCode.BadRequest, firstStatus);
            Assert.Equal(HttpStatusCode.BadRequest, secondStatus);
            Assert.Equal("TwoFactorCodeInvalid", firstCode);
            Assert.Equal("TwoFactorCodeInvalid", secondCode);
        }

        // Ambos fallos quedaron contados: el perdedor de la carrera re-leyó el challenge vigente
        // y reintentó su incremento (H-06 — el fallo nunca se pierde).
        var afterRace = await ReadChallengeStateAsync(factory, TwoFactorTestSupport.AdminEmail);
        Assert.Equal(2, afterRace.FailedCount);
        Assert.False(afterRace.IsLocked);

        // Tres fallos SERIALES más sobre el mismo challenge: el 5º EN TOTAL siempre BLOQUEA.
        HttpResponseMessage? last = null;
        for (var attempt = 3; attempt <= 5; attempt++)
        {
            last?.Dispose();
            last = await client.SendAsync(TwoFactorTestSupport.Post(
                VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":"00000{attempt}"}"""));

            if (attempt < 5)
            {
                Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);
            }
        }

        var (lockedStatus, lockedCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(last!);
        Assert.Equal(HttpStatusCode.Forbidden, lockedStatus);
        Assert.Equal("TwoFactorLocked", lockedCode);

        var finalState = await ReadChallengeStateAsync(factory, TwoFactorTestSupport.AdminEmail);
        Assert.Equal(5, finalState.FailedCount);
        Assert.True(finalState.IsLocked);
    }

    [Fact]
    public async Task Verify_ConcurrentSameRecoveryCode_IssuesExactlyOneSession()
    {
        using var factory = TwoFactorTestSupport.CreateFactory();
        var userId = await TwoFactorTestSupport.SeedUserAsync(factory);
        var (codes, _) = await TwoFactorTestSupport.EnableTwoFactorAsync(factory);

        var client = factory.CreateClient(TwoFactorTestSupport.CookieLessClient);
        var (challenge, _) = await TwoFactorTestSupport.LoginChallengeAsync(client);

        // Línea base de sesiones: el login que activó el 2FA ya emitió la SUYA (cookie de ese
        // login); la carrera solo debe añadir EXACTAMENTE UNA sesión nueva.
        var tokensBefore = await CountRefreshTokensAsync(factory, userId);

        // DOS verify PARALELOS con el MISMO código de recuperación NO usado (S-05).
        var first = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(codes[0])}}}"""));
        var second = client.SendAsync(TwoFactorTestSupport.Post(
            VerifyPath, $$"""{"two-factor-token":{{Json(challenge)}},"code":{{Json(codes[0])}}}"""));
        await Task.WhenAll(first, second);

        using var winner = first.Result;
        using var loser = second.Result;
        var statuses = new[] { winner.StatusCode, loser.StatusCode };

        Assert.All(statuses, status => Assert.True(
            (int)status < 500,
            $"5xx en la carrera del recovery code: {(int)status}"));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(status => status == HttpStatusCode.Unauthorized));

        var (loserStatus, loserCode, _, _) = await TwoFactorTestSupport.ReadProblemAsync(
            winner.StatusCode == HttpStatusCode.OK ? loser : winner);
        Assert.Equal(HttpStatusCode.Unauthorized, loserStatus);
        Assert.Equal("TwoFactorTokenInvalid", loserCode);

        // EXACTAMENTE UNA sesión nueva: el perdedor no confirmó su INSERT (la escritura
        // condicional falló ANTES de emitir tokens).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var tokens = await db.RefreshTokens.ToListAsync();
            Assert.Equal(tokensBefore + 1, tokens.Count(token => token.UserId.Value == userId));
        }

        // El código quedó consumido UNA sola vez (S-05: consumo atómico, UsedAt token).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var users = await db.Users.Include(user => user.RecoveryCodes).ToListAsync();
            var user = Assert.Single(users, candidate => candidate.Email.Value == TwoFactorTestSupport.AdminEmail);
            Assert.Equal(1, user.RecoveryCodes.Count(code => code.IsUsed));
        }
    }

    // ---------- helpers ----------

    /// <summary>Número de refresh tokens vivos del usuario (los de sus logins previos incluidos).</summary>
    private static async Task<int> CountRefreshTokensAsync(FixedfyApiFactory factory, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var tokens = await db.RefreshTokens.ToListAsync();
        return tokens.Count(token => token.UserId.Value == userId);
    }

    /// <summary>Estado persistido del challenge del usuario (FailedCount es el token H-06).</summary>
    private static async Task<(int FailedCount, bool IsLocked)> ReadChallengeStateAsync(
        FixedfyApiFactory factory,
        string email)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var users = await db.Users.Include(user => user.TwoFactorChallenges).ToListAsync();
        var user = Assert.Single(users, candidate => candidate.Email.Value == email);
        var challenge = Assert.Single(user.TwoFactorChallenges);
        return (challenge.FailedCount, challenge.IsLocked);
    }

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
