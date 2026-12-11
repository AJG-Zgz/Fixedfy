using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 003/DB-01 (spec 003, §3): mapeo EF de <see cref="Organization"/>/<see cref="Membership"/>.
/// Puntos de contrato: (1) <see cref="Membership"/> queda sujeta al filtro global de tenant de la
/// convención existente (sin segundo mecanismo) y la comparación VO→Guid se traduce a SQL en el
/// motor; (2) <see cref="Organization"/> NO se filtra (es la entidad tenant); (3) los índices
/// únicos globales (F-01/F-05) y las FKs restrictivas arbitran las reglas. Las entidades se crean
/// SIEMPRE por la raíz del agregado (hijas solo vía raíz). Las restricciones se verifican offline
/// contra SQLite real (mismo criterio que <see cref="IdentitySchemaConstraintsTests"/>); la
/// validación dual-BD vive en <see cref="TenancySchemaDualDatabaseTests"/>.
/// </summary>
public sealed class TenancyModelMappingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Cadena de diseño puro (SQLite in-memory es la única que se abre, en los tests de constraint).
    private const string DesignOnlyConnectionString = "Host=localhost;Database=fixedfy_tenancy_tests";

    private static readonly TestClock Clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    // ---------- Filtro global sobre Membership (propiedad VO convertida a Guid) ----------

    [Fact]
    public void Membership_IsFilteredByConvention_WithTenantOfContext()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var entityType = context.Model.FindEntityType(typeof(Membership));
        Assert.NotNull(entityType);

        var filter = entityType.GetQueryFilter();
        Assert.NotNull(filter);

        // Membership real (fábrica pública de la raíz: hijas solo vía raíz). El tenant del
        // contexto es la organización de la membership creada.
        var ownMembership = CreateMemberOf();
        var foreignMembership = CreateMemberOf();

        using (var contextForOwn = CreateContext(new FakeTenantContext(ownMembership.OrganizationId.Value)))
        {
            var ownFilter = contextForOwn.Model.FindEntityType(typeof(Membership))!.GetQueryFilter();
            Assert.NotNull(ownFilter);

            var ownPredicate = (Func<Membership, bool>)ownFilter.Compile();
            Assert.True(ownPredicate(ownMembership), "El filtro no admite una membership de la organización del contexto.");
            Assert.False(
                ownPredicate(foreignMembership),
                "El filtro admite una membership de OTRA organización (fuga A ve B).");

            // SQL compilado (solo traducción; jamás se abre conexión): la comparación VO→Guid del
            // filtro se traduce con el valor del contexto activo en los parámetros.
            var ownSql = contextForOwn.Set<Membership>().ToQueryString();
            Assert.Contains("WHERE", ownSql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(
                ownMembership.OrganizationId.Value.ToString(), ownSql, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Membership_NullTenantContext_FilterMatchesNothing()
    {
        using var context = CreateContext(NullTenantContext.Instance);

        var entityType = context.Model.FindEntityType(typeof(Membership));
        Assert.NotNull(entityType);
        var filter = entityType.GetQueryFilter();
        Assert.NotNull(filter);

        var predicate = (Func<Membership, bool>)filter.Compile();
        Assert.False(
            predicate(CreateMemberOf()),
            "Sin contexto de tenant el filtro coincide con filas (contrato: cero filas, nunca 'todas').");

        // EF pliega la comparación nullificada a un predicado falsamente constante en el motor.
        var sql = context.Set<Membership>().ToQueryString();
        var where = sql[sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase)..];
        Assert.True(
            where.Contains("FALSE", StringComparison.OrdinalIgnoreCase)
            || where.Contains("0 = 1", StringComparison.OrdinalIgnoreCase)
            || where.Contains("= 0", StringComparison.OrdinalIgnoreCase),
            $"El SQL sin contexto debería plegar a falso: {sql}");
    }

    [Fact]
    public void Membership_SharedModelCache_FilterReEvaluatedPerContextInstance()
    {
        using var contextA = CreateContext(new FakeTenantContext(TenantA), isolateModel: false);
        var sqlA = contextA.Set<Membership>().ToQueryString();
        Assert.Contains(TenantA.ToString(), sqlA, StringComparison.OrdinalIgnoreCase);

        using var contextB = CreateContext(new FakeTenantContext(TenantB), isolateModel: false);
        var sqlB = contextB.Set<Membership>().ToQueryString();
        Assert.Contains(TenantB.ToString(), sqlB, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TenantA.ToString(), sqlB, StringComparison.OrdinalIgnoreCase);

        // Sobre el MISMO modelo cacheado, sin contexto el plan pliega a falso (no filas ajenas).
        using var contextNull = CreateContext(NullTenantContext.Instance, isolateModel: false);
        var sqlNull = contextNull.Set<Membership>().ToQueryString();
        var where = sqlNull[sqlNull.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase)..];
        Assert.True(
            where.Contains("FALSE", StringComparison.OrdinalIgnoreCase)
            || where.Contains("0 = 1", StringComparison.OrdinalIgnoreCase)
            || where.Contains("= 0", StringComparison.OrdinalIgnoreCase),
            $"El SQL sin contexto sobre el modelo compartido debería plegar a falso: {sqlNull}");
    }

    // ---------- Organization: entidad tenant, NO filtrada ----------

    [Fact]
    public void Organization_IsNotTenantFiltered_IsTheTenantEntity()
    {
        using var context = CreateContext(new FakeTenantContext(TenantA));

        var entityType = context.Model.FindEntityType(typeof(Organization));
        Assert.NotNull(entityType);

        // Sin propiedad OrganizationId no entra en la convención: sin filtro, sin índice de tenant.
        Assert.Null(entityType.FindProperty(TenantModelConvention.OrganizationIdPropertyName));
        Assert.Null(entityType.GetQueryFilter());

        var sql = context.Set<Organization>().ToQueryString();
        Assert.DoesNotContain("WHERE", sql, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Restricciones del esquema (SQLite real) ----------

    /// <summary>F-05: slug único GLOBAL — dos organizaciones no pueden compartir slug.</summary>
    [Fact]
    public async Task Organization_DuplicateSlug_IsRejected()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateSqliteContext(connection);

        db.Organizations.Add(ProvisionOrganization("tenant-a"));
        db.Organizations.Add(ProvisionOrganization("tenant-a"));

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>F-01: UserId único GLOBAL — un usuario no puede tener dos memberships.</summary>
    [Fact]
    public async Task Membership_DuplicateUserId_IsRejectedEvenAcrossOrganizations()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateSqliteContext(connection);

        var user = CreateUser();
        db.Users.Add(user);

        // Ambas memberships pertenecen al MISMO usuario: la segunda viola UX_Memberships_UserId.
        var organizationA = ProvisionOrganization("tenant-a");
        Assert.True(organizationA.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, Clock).IsSuccess);
        var organizationB = ProvisionOrganization("tenant-b");
        Assert.True(organizationB.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, Clock).IsSuccess);

        db.Organizations.AddRange(organizationA, organizationB);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>FK restrictiva: una membership exige usuario existente (Users.Id).</summary>
    [Fact]
    public async Task Membership_UnknownUser_IsRejected()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateSqliteContext(connection);

        var organization = ProvisionOrganization("tenant-a");
        var added = organization.AddMembership(
            UserId.From(Guid.NewGuid()), // sin fila en Users
            Role.Agent,
            MembershipStatus.Active,
            passwordChangeRequired: false,
            Clock);
        Assert.True(added.IsSuccess, added.IsFailure ? added.Error.Code : string.Empty);

        db.Organizations.Add(organization);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>FK restrictiva: borrar un usuario con membership viva está restringido.</summary>
    [Fact]
    public async Task User_DeletedWithMembership_IsRestricted()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateSqliteContext(connection);

        var user = CreateUser();
        db.Users.Add(user);
        var organization = ProvisionOrganization("tenant-a");
        Assert.True(organization.AddMembership(
            user.Id, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, Clock).IsSuccess);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        db.Users.Remove(user);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ---------- helpers ----------

    /// <summary>
    /// Membership real, creada por la RAÍZ (hijas solo vía raíz) con organización de id aleatorio.
    /// </summary>
    private static Membership CreateMemberOf()
    {
        var provisioned = Organization.Provision(
            "Test Org",
            $"org-{Guid.NewGuid():N}",
            UserId.From(Guid.NewGuid()),
            Clock);
        Assert.True(provisioned.IsSuccess, provisioned.IsFailure ? provisioned.Error.Code : string.Empty);

        return provisioned.Value.Memberships.Single();
    }

    private static User CreateUser() => User.Create(
        Email.Create("admin@fixedfy.test").Value,
        PasswordHash.CreateFromHash("hash"),
        Clock).Value;

    private static Organization ProvisionOrganization(string slug) => Organization.Provision(
        "Test Org", slug, null, Clock).Value;

    private static FixedfyDbContext CreateContext(ITenantContext tenantContext, bool isolateModel = true)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>();

        // Solo model building / compilación de consultas: ninguna cadena apunta a un servidor real.
        options.UseNpgsql(DesignOnlyConnectionString);

        if (isolateModel)
        {
            options.ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKeyFactory>();
        }

        return new FixedfyDbContext(options.Options, tenantContext);
    }

    private static FixedfyDbContext CreateSqliteContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        var db = new FixedfyDbContext(options, NullTenantContext.Instance);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class PerInstanceModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime)
            => (context.GetType(), context, designTime);
    }
}
