using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 003/DB-01 + DB-001 (spec 017): el seed de desarrollo materializa el tenant completo
/// (organización + usuario admin + membership <c>TenantAdmin</c>/<c>Active</c>) de forma
/// IDEMPOTENTE y en un solo <c>SaveChanges</c>. La organización la crea SIEMPRE el seed con el id
/// estable <see cref="DevSeedData.TenantId"/> (fijado sobre la raíz Added ANTES de crear ninguna
/// hija): la migración <c>AddTenancySchema</c> ya no siembra datos (DB-001). Las verificaciones de
/// membership se leen CON un contexto de tenant que coincide (el filtro global también gobierna la
/// carga de navegaciones: con contexto nulo un <c>Include</c> devuelve la colección vacía aunque
/// existan filas).
/// </summary>
public sealed class DevSeedTenancyTests
{
    private static readonly Guid SeedTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task DevSeedRunner_WithMigratedDatabase_SeedsMembershipAndKeepsStableOrganizationId()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        await using (var setup = CreateContext(connection, NullTenantContext.Instance))
        {
            await setup.Database.MigrateAsync(); // DB-001: la BD fresh migrada NO lleva organizaciones

            // La migración NO siembra: cero organizaciones antes del seed.
            Assert.Equal(0, await setup.Organizations.CountAsync());
        }

        using var provider = BuildProvider(connection);
        var runner = CreateRunner(provider);

        runner.Run();

        await using var db = CreateContext(connection, NullTenantContext.Instance);
        var organization = await db.Organizations.SingleAsync();

        // El seed creó la org con el id ESTABLE (fijado por el runner sobre la raíz Added).
        Assert.Equal(SeedTenantId, organization.Id.Value);

        var user = await db.Users.SingleAsync();
        Assert.Equal(DevSeedData.AdminEmail, (string)user.Email);

        // La membership la completó el seed POR LA RAÍZ: TenantAdmin/Active, en la org del seed.
        await using var dbTenant = CreateContext(connection, new FakeTenantContext(SeedTenantId));
        var membership = await dbTenant.Memberships.SingleAsync();
        Assert.Equal(organization.Id, membership.OrganizationId);
        Assert.Equal(user.Id, membership.UserId);
        Assert.Equal(Role.TenantAdmin.Value, (string)membership.Role);
        Assert.Equal(MembershipStatus.Active.Value, (string)membership.Status);
        Assert.False(membership.PasswordChangeRequired);
        Assert.NotNull(membership.ActivatedAt);

        // Idempotencia en la MISMA BD migrada: la segunda ejecución no duplica nada.
        runner.Run();

        Assert.Equal(1, await db.Organizations.CountAsync());
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Equal(1, await dbTenant.Memberships.CountAsync());
    }

    [Fact]
    public async Task DevSeedRunner_SecondRun_DoesNotDuplicateOrganizationUserOrMembership()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        // Ruta EnsureCreated (sin migración): el seed crea la organización vía Provision — misma
        // mecánica que en BD migrada desde DB-001 (la migración ya no siembra).
        await using (var setup = CreateContext(connection, NullTenantContext.Instance))
        {
            setup.Database.EnsureCreated();
        }

        using var provider = BuildProvider(connection);
        var runner = CreateRunner(provider, out var log);

        runner.Run();
        AssertSeedApplied(log);

        var firstOrgId = await SingleOrganizationIdAsync(connection);

        // Segunda ejecución sobre el MISMO estado: cero duplicados (idempotencia). Runner y logger
        // NUEVOS: la aserción es real para ESTA ejecución (el log no se comparte con la primera).
        var secondRunner = CreateRunner(provider, out var secondLog);
        secondRunner.Run();
        AssertSeedApplied(secondLog);

        await using var db = CreateContext(connection, NullTenantContext.Instance);
        Assert.Equal(1, await db.Organizations.CountAsync());
        Assert.Equal(1, await db.Users.CountAsync());

        var organization = await db.Organizations.SingleAsync();
        Assert.Equal(firstOrgId, organization.Id.Value);

        // La membership del usuario sigue siendo UNA (sin duplicados): con el tenant de la
        // organización creada el filtro global ve sus filas.
        await using var dbTenant = CreateContext(connection, new FakeTenantContext(firstOrgId));
        Assert.Equal(1, await dbTenant.Memberships.CountAsync());
    }

    [Fact]
    public async Task DevSeedRunner_UserExistsWithoutMembership_AddsTenantAdminActiveMembership()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        // BD previa a spec 003: usuario existente sin organización ni membership.
        await using (var setup = CreateContext(connection, NullTenantContext.Instance))
        {
            setup.Database.EnsureCreated();
            setup.Users.Add(User.Create(
                Email.Create(DevSeedData.AdminEmail).Value,
                PasswordHash.CreateFromHash("hash"),
                new TestClock()).Value);
            await setup.SaveChangesAsync();
        }

        using var provider = BuildProvider(connection);
        CreateRunner(provider).Run();

        await using var db = CreateContext(connection, NullTenantContext.Instance);
        Assert.Equal(1, await db.Organizations.CountAsync());
        Assert.Equal(1, await db.Users.CountAsync());

        var organization = await db.Organizations.SingleAsync();
        await using var dbTenant = CreateContext(connection, new FakeTenantContext(organization.Id.Value));
        var membership = await dbTenant.Memberships.SingleAsync();
        Assert.Equal(Role.TenantAdmin.Value, (string)membership.Role);
        Assert.Equal(MembershipStatus.Active.Value, (string)membership.Status);
    }

    // ---------- helpers ----------

    private static void AssertSeedApplied(CapturingLogger log)
        => Assert.True(
            log.Messages.Any(message => message.Contains("Seed de desarrollo aplicado", StringComparison.Ordinal)),
            "El seed no se aplicó. Log: " + string.Join(" | ", log.Messages));

    private static DevSeedRunner CreateRunner(IServiceProvider provider) => CreateRunner(provider, out _);

    private static DevSeedRunner CreateRunner(IServiceProvider provider, out CapturingLogger logger)
    {
        logger = new CapturingLogger();
        return new DevSeedRunner(
            "Development",
            logger,
            provider.GetRequiredService<IServiceScopeFactory>(),
            writeToDatabase: true);
    }

    private static ServiceProvider BuildProvider(SqliteConnection connection)
    {
        var services = new ServiceCollection();

        // El seed corre en el arranque del host, sin contexto de tenant resuelto.
        services.AddSingleton<ITenantContext>(NullTenantContext.Instance);
        services.AddSingleton<Fixedfy.Domain.Identity.IPasswordHasher>(new Argon2PasswordHasher(
            Options.Create(new Argon2Options { MemoryKb = 8192, Iterations = 2, Parallelism = 1 })));

        var clock = new SystemDateTimeProvider();
        services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(clock);
        services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);

        services.AddDbContext<FixedfyDbContext>(options => options.UseSqlite(connection));

        return services.BuildServiceProvider();
    }

    private static async Task<Guid> SingleOrganizationIdAsync(SqliteConnection connection)
    {
        await using var db = CreateContext(connection, NullTenantContext.Instance);
        var organization = await db.Organizations.SingleAsync();
        return organization.Id.Value;
    }

    /// <summary>
    /// Contexto de prueba sobre la MISMA conexión (BD <c>:memory:</c> viva). El <c>ITenantContext</c>
    /// decidido aquí gobierna el filtro global —incluida la carga de navegaciones—.
    /// </summary>
    private static FixedfyDbContext CreateContext(SqliteConnection connection, ITenantContext tenantContext)
    {
        connection.Open(); // idempotente: conserva la BD :memory: viva

        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private sealed class CapturingLogger : ILogger<DevSeedRunner>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add($"{logLevel}: {formatter(state, exception)}");
    }

    private sealed class TestClock : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
