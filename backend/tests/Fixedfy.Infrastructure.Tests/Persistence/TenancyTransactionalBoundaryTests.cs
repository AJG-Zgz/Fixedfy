using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Boundary transaccional único del provisioning (spec 003, H3/design §2.2): el caso de uso toca
/// DOS agregados (<c>Organization</c>+<c>Membership</c> y <c>User</c>) sobre un único
/// <c>DbContext</c> scoped y un solo <c>SaveChanges</c>, de modo que ante una carrera de slug
/// (constraint único como árbitro, H13) NO queda fila huérfana: el perdedor no persiste NADA y
/// obtiene <c>409 SlugTaken</c>, jamás un 500. Sqlite in-memory real (migración aplicada); la
/// batería dual-BD de CI repite el patrón contra Postgres/SQL Server.
/// </summary>
public sealed class TenancyTransactionalBoundaryTests
{
    [Fact]
    public async Task Provision_SlugUniqueIndexRaceAtSaveChanges_PersistsNothing()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await MigrateAsync(connection);

        // Interceptor: cuando el handler ejecuta SU SaveChanges (después de las precomprobaciones,
        // que ya no ven esta fila), el ganador de la carrera confirma la organización con el MISMO
        // slug en la BD; el INSERT del perdedor viola UX_Organizations_Slug y la violación se
        // traduce a la excepción tipada del puerto → 409 SlugTaken (H13), sin filas huérfanas.
        var race = new SlugRaceInterceptor(connection);
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(race)
            .Options;

        await using var dbContext = new FixedfyDbContext(options, NullTenantContext.Instance);
        var users = new EfUserRepository(dbContext);
        var organizations = new EfOrganizationRepository(dbContext);
        var handler = CreateHandler(users, organizations);

        var result = await handler.Handle(
            new ProvisionOrganizationCommand("Acme Soporte", "acme", "ana@acme.test", "S3gura!2026", "10.0.0.1"),
            default);

        Assert.True(race.RaceInjected, "el interceptor debió simular la ganadora de la carrera");
        Assert.True(result.IsFailure, result.IsSuccess ? string.Empty : result.Error.Description);
        Assert.Equal(TenancyErrors.SlugTaken.Code, result.Error.Code);

        // Rollback parcial (H3): ni User ni Organization ni Membership del perdedor quedan en BD.
        await using var check = new FixedfyDbContext(options, NullTenantContext.Instance);
        // Solo la ganadora de la carrera ("acme" una única vez; la org del seed es el backfill).
        var winnerOrganization = await check.Organizations.SingleAsync(
            organization => (string)organization.Slug == "acme");
        Assert.Equal(0, await check.Users.CountAsync());               // sin usuario huérfano
        // Sin membership huérfana: el filtro global de la org ganadora ve CERO memberships
        // (la ganadora no tiene fundador y la membership del perdedor se revirtió con el save).
        Assert.Equal(0, await CheckMembershipCountAsync(connection, winnerOrganization.Id.Value));

        var userRepository = new EfUserRepository(check);
        Assert.Null(await userRepository.FindByEmailAsync("ana@acme.test"));
    }

    /// <summary>Saneamiento: con los repos REALES y sin carrera, el único SaveChanges persiste
    /// los tres elementos (Organization + Membership + User) en una transacción.</summary>
    [Fact]
    public async Task Provision_Success_RealRepositories_PersistsAllThreeAggregates()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await MigrateAsync(connection);

        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var dbContext = new FixedfyDbContext(options, NullTenantContext.Instance);
        var users = new EfUserRepository(dbContext);
        var organizations = new EfOrganizationRepository(dbContext);
        var handler = CreateHandler(users, organizations);

        var result = await handler.Handle(
            new ProvisionOrganizationCommand("Acme Soporte", "acme", "ana@acme.test", "S3gura!2026", "10.0.0.1"),
            default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Description : string.Empty);
        // La org del seed (backfill de la migración) + la provisionada, con sus 3 piezas juntas.
        Assert.Equal(1, await dbContext.Organizations.CountAsync(organization => (string)organization.Slug == "acme"));
        Assert.Equal(1, await dbContext.Users.CountAsync());
        Assert.Equal(1, await CheckMembershipCountAsync(connection, result.Value.OrganizationId));
    }

    /// <summary>
    /// H3 (T6): fallo FORZADO en el único <c>SaveChanges</c> del boundary, después de preparar los
    /// tres agregados — nada se persiste a medias (ni <c>Organizations</c> ni <c>Memberships</c>
    /// ni <c>Users</c>) y el fallo sube LIMPIO (excepción del save, sin resultado parcial): el
    /// host lo traduce a ProblemDetails 500 sin detalle interno (cobertura de fuga ya existente
    /// en <c>ProblemDetailsMiddlewareTests</c>). Complementa el caso de carrera de slug
    /// (<see cref="Provision_SlugUniqueIndexRaceAtSaveChanges_PersistsNothing"/>): el rollback es
    /// propiedad del boundary único, no de la violación de constraint en particular.
    /// </summary>
    [Fact]
    public async Task Provision_SaveChangesForcedFailure_PersistsNothingAndPropagates()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await MigrateAsync(connection);

        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(new ForcedFailureInterceptor())
            .Options;

        await using var dbContext = new FixedfyDbContext(options, NullTenantContext.Instance);
        var users = new EfUserRepository(dbContext);
        var organizations = new EfOrganizationRepository(dbContext);
        var handler = CreateHandler(users, organizations);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(
            new ProvisionOrganizationCommand("Acme Soporte", "acme", "ana@acme.test", "S3gura!2026", "10.0.0.1"),
            default));

        // Rollback parcial (H3): cero filas huérfanas — ni el usuario ni la org "acme" ni su
        // membership sobreviven al fallo del save. DB-001 (spec 017): la migración ya no siembra
        // la org del seed, así que tras el fallo NO queda NINGUNA organización en la BD fresh
        // (y, por tanto, cero memberships en todo el sistema).
        await using var check = new FixedfyDbContext(options, NullTenantContext.Instance);
        Assert.Equal(0, await check.Users.CountAsync());
        Assert.Equal(0, await check.Organizations.CountAsync(organization => (string)organization.Slug == "acme"));
        Assert.Equal(0, await check.Organizations.CountAsync());
        Assert.Equal(0, await check.Memberships.IgnoreQueryFilters().CountAsync());

        var userRepository = new EfUserRepository(check);
        Assert.Null(await userRepository.FindByEmailAsync("ana@acme.test"));
    }

    // ---------- helpers ----------

    private static ProvisionOrganizationCommandHandler CreateHandler(
        EfUserRepository users,
        EfOrganizationRepository organizations)
        => new(
            organizations,
            users,
            new TestPasswordHasher(),
            new TestRateLimiter(),
            new TestClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)),
            new TestPublisher(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

    private static async Task MigrateAsync(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>().UseSqlite(connection).Options;
        await using var db = new FixedfyDbContext(options, NullTenantContext.Instance);
        await db.Database.MigrateAsync();
    }

    /// <summary>
    /// Las Memberships están sujetas al filtro global; la comprobación usa el contexto con el
    /// tenant indicado (patrón del seed, <c>DevSeedTenantContext</c>).
    /// </summary>
    private static async Task<int> CheckMembershipCountAsync(SqliteConnection connection, Guid tenantId)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>().UseSqlite(connection).Options;
        await using var db = new FixedfyDbContext(options, new FixedTenantContext(tenantId));
        return await db.Memberships.CountAsync();
    }

    /// <summary>
    /// Simula el GANADOR de la carrera: en el primer <c>SaveChanges</c> del contexto del handler
    /// (tras las precomprobaciones, que ya no ven esta fila) confirma una organización con el
    /// MISMO slug usando un contexto aparte SIN interceptor (evita recursión); el INSERT del
    /// perdedor viola <c>UX_Organizations_Slug</c> contra el motor real.
    /// </summary>
    private sealed class SlugRaceInterceptor(SqliteConnection connection) : SaveChangesInterceptor
    {
        public bool RaceInjected { get; private set; }

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            InjectRaceOnce();
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            InjectRaceOnce();
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        private void InjectRaceOnce()
        {
            if (RaceInjected)
            {
                return;
            }

            RaceInjected = true;

            var competingOptions = new DbContextOptionsBuilder<FixedfyDbContext>()
                .UseSqlite(connection)
                .Options;

            using var competing = new FixedfyDbContext(competingOptions, NullTenantContext.Instance);
            competing.Organizations.Add(Organization.Provision(
                "Acme Winner", "acme", null, new TestClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero))).Value);
            competing.SaveChanges();
        }
    }

    /// <summary>
    /// Fallo forzado (H3): TODO <c>SaveChanges</c> del contexto del handler lanza una excepción
    /// genérica DESPUÉS de que los agregados estén preparados (AddAsync ya llamado): simula un
    /// fallo del motor en el commit para verificar el rollback del boundary único.
    /// </summary>
    private sealed class ForcedFailureInterceptor : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
            => throw new InvalidOperationException("FALLO-FORZADO-H3: commit simulado fallido");

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("FALLO-FORZADO-H3: commit simulado fallido");
    }

    private sealed class TestRateLimiter : IRateLimiter
    {
        public Task<RateLimitDecision> CheckAsync(
            string partitionKey,
            int maxRequests,
            TimeSpan window,
            CancellationToken cancellationToken = default)
            => Task.FromResult(RateLimitDecision.Allow(maxRequests));
    }

    private sealed class TestPasswordHasher : IPasswordHasher
    {
        public string Hash(string password) => "test-hash:" + password;
        public bool Verify(string password, string hash) => hash == Hash(password);
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class TestPublisher : IPublisher
    {
        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification
            => Task.CompletedTask;

        public Task Publish(object notification, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class FixedTenantContext(Guid tenantId) : Fixedfy.Application.Ports.ITenantContext
    {
        public Guid? TenantId => tenantId;
    }
}
