using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Identificadores exactos del seed de desarrollo (AGENTS.md §8; delta <c>data-platform</c>
/// "Sin credenciales de producción en seed"). El dominio <c>.test</c> garantiza que ninguna
/// dirección puede ser una cuenta real y <c>Admin123!</c> es la contraseña PÚBLICAMENTE documentada
/// para entornos locales: no es un secreto y está prohibida fuera de Development/Test.
/// </summary>
public static class DevSeedData
{
    /// <summary>Slug de la organización de pruebas.</summary>
    public const string TenantSlug = "test-tenant";

    /// <summary>Cuenta de administración de pruebas (ficticia, dominio .test).</summary>
    public const string AdminEmail = "admin@fixedfy.test";

    /// <summary>Contraseña de desarrollo documentada en AGENTS.md §8. SOLO Development/Test.</summary>
    public const string AdminPasswordDevelopmentOnly = "Admin123!";

    /// <summary>
    /// Organización estable del seed de desarrollo (id fijado por <see cref="DevSeedRunner"/> al
    /// provisionar; la migración AddTenancySchema ya no siembra datos — DB-001, spec 017).
    /// </summary>
    public static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Nombre visible de la organización del seed (slug: <see cref="TenantSlug"/>).</summary>
    public const string OrganizationName = "Test Tenant";
}

/// <summary>
/// Gate del seed: la autoridad es el nombre de entorno autoritativo del host
/// (<c>builder.Environment.EnvironmentName</c> en Api — misma fuente del gate Sqlite de 3.4/3.5).
/// BE-02/03/04 (auditoría 10.2): la semántica es exactamente la allowlist compartida
/// <see cref="Environments.SandboxEnvironments.IsSandbox"/> — un único predicado de sandbox para
/// todos los gates por entorno; Staging/Production/desconocido quedan fuera (fail-closed).
/// </summary>
public static class DevSeedGate
{
    /// <summary><see langword="true"/> únicamente para Development/Test (trim, case-insensitive).</summary>
    public static bool IsSeedEnvironment(string? environmentName)
        => Environments.SandboxEnvironments.IsSandbox(environmentName);
}

/// <summary>
/// Runner del paso de seed de desarrollo (tareas 4.5 y 003/DB-01; DB-001 de la spec 017). Materializa
/// de forma IDEMPOTENTE el tenant de desarrollo completo: organización <c>test-tenant</c> (id
/// estable <see cref="DevSeedData.TenantId"/>, fijado aquí sobre la raíz Added — la migración
/// <c>AddTenancySchema</c> ya NO siembra datos), usuario <c>admin@fixedfy.test</c> y su membership
/// <c>TenantAdmin</c>/<c>Active</c>, en UN solo <c>SaveChanges</c>. El alojamiento como
/// <c>IHostedService</c> vive en Api (adaptador <c>DevSeedHostedService</c>): Infrastructure no
/// referencia Hosting.Abstractions (sin dependencia nueva).
/// </summary>
/// <remarks>
/// <para>
/// Doble defensa: la composición solo ofrece el adaptador en Development/Test (gate en Api) y el
/// propio <see cref="Run"/> re-evalúa el gate: aun instanciado a la fuerza con Production, el paso
/// no ejecuta. Nunca se loguea la contraseña (AGENTS §8/§10).
/// </para>
/// <para>
/// Contexto de tenant del seed: el filtro global de <see cref="Membership"/> está enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c> y EF TAMBIÉN lo aplica a las navegaciones cargadas
/// (Include/carga explícita), de modo que con el contexto de arranque sin tenant la comprobación
/// de idempotencia vería cero memberships y volvería a insertar (violación de
/// <c>UX_Memberships_UserId</c>). Por eso el seed construye su <see cref="FixedfyDbContext"/> con
/// un <see cref="ITenantContext"/> que resuelve SIEMPRE su propio tenant (<see cref="DevSeedData.TenantId"/>,
/// constante del seed, nunca un valor del cliente): la comprobación usa el filtro como está
/// diseñado —sin <c>IgnoreQueryFilters</c> y sin SQL crudo— y la unicidad final la arbitran los
/// índices únicos (<c>UX_Organizations_Slug</c>, <c>UX_Users_Email</c>, <c>UX_Memberships_UserId</c>)
/// ante carreras de arranque.
/// </para>
/// </remarks>
public sealed class DevSeedRunner
{
    private readonly string? _environmentName;
    private readonly ILogger<DevSeedRunner> _logger;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly bool _writeToDatabase;

    /// <summary>Crea el runner con el entorno autoritativo del host y su logger.</summary>
    public DevSeedRunner(string? environmentName, ILogger<DevSeedRunner> logger)
        : this(environmentName, logger, scopeFactory: null, writeToDatabase: false)
    {
    }

    /// <summary>
    /// Crea el runner con escritura opcional en BD (spec 002). En hosts de prueba con base de
    /// datos inalcanzable se desactiva (<c>Database:Seed=false</c>) para no penalizar el arranque;
    /// el gate de entorno se evalúa SIEMPRE.
    /// </summary>
    public DevSeedRunner(
        string? environmentName,
        ILogger<DevSeedRunner> logger,
        IServiceScopeFactory? scopeFactory,
        bool writeToDatabase)
    {
        _environmentName = environmentName;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scopeFactory = scopeFactory;
        _writeToDatabase = writeToDatabase;
    }

    /// <summary>
    /// <see langword="true"/> si el paso controlado ejecutó (observable para los tests del gate).
    /// </summary>
    public bool SeedStepExecuted { get; private set; }

    /// <summary>Ejecuta el paso del seed solo si el entorno lo autoriza.</summary>
    public void Run()
    {
        if (!DevSeedGate.IsSeedEnvironment(_environmentName))
        {
            // Defensivo: no debe llegar nunca (el registro ya filtra por el mismo gate).
            _logger.LogWarning("Paso de seed invocado fuera de Development/Test; ignorado.");
            return;
        }

        ExecuteStep();
    }

    /// <summary>
    /// Materializa el usuario de desarrollo (<c>admin@fixedfy.test</c>, tenant estable) de forma
    /// idempotente cuando la escritura está habilitada. Cualquier fallo de BD se registra sin PII
    /// y no tumba el arranque (dev puede levantar antes que la migración).
    /// </summary>
    private void ExecuteStep()
    {
        SeedStepExecuted = true;

        // Sin PII real ni secretos: dominio .test ficticio y sin contraseña en el log (AGENTS §8).
        _logger.LogInformation(
            "Seed de desarrollo reconocido: tenant={TenantSlug}, admin={AdminEmail}, write={Write}.",
            DevSeedData.TenantSlug,
            DevSeedData.AdminEmail,
            _writeToDatabase);

        if (!_writeToDatabase || _scopeFactory is null)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<FixedfyDbContext>>();
            var passwordHasher = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Identity.IPasswordHasher>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            // Contexto con el tenant del propio seed: el filtro global de Membership (enraizado en
            // CurrentTenantId y aplicado también a navegaciones) ve las memberships del tenant seed.
            using var dbContext = new FixedfyDbContext(options, new DevSeedTenantContext());

            // Idempotencia: leer ANTES de escribir.
            var organization = dbContext.Organizations
                .FirstOrDefault(organization => (string)organization.Slug == DevSeedData.TenantSlug);

            var user = dbContext.Users.FirstOrDefault(user => (string)user.Email == DevSeedData.AdminEmail);

            var userAdded = false;
            if (user is null)
            {
                var email = Fixedfy.Domain.Identity.ValueObjects.Email.Create(DevSeedData.AdminEmail).Value;
                var passwordHash = Fixedfy.Domain.Identity.ValueObjects.PasswordHash.CreateFromHash(
                    passwordHasher.Hash(DevSeedData.AdminPasswordDevelopmentOnly));

                // Spec 003, ola 2 (H4): `User.Create` ya no lleva tenantId — el tenant vive SOLO en
                // la membership (el seed provisiona la organización con id estable
                // DevSeedData.TenantId; aquí solo se enlaza el usuario a ella).
                var created = Fixedfy.Domain.Identity.User.Create(email, passwordHash, clock);
                if (created.IsFailure)
                {
                    _logger.LogWarning("Seed de desarrollo: usuario no creado ({Code}).", created.Error.Code);
                    return;
                }

                user = created.Value;
                userAdded = true;
            }

            // Membership necesaria si el usuario es nuevo o si (consultado CON el filtro sobre el
            // tenant del seed) no tiene ninguna membership. Con F-01 solo puede tener UNA en todo
            // el sistema: si perteneciera a otra organización, AddMembership falla con
            // UserAlreadyMember y el seed lo registra (no se puede ni se debe "mover").
            var membershipNeeded = userAdded ||
                !dbContext.Memberships.Any(membership => membership.UserId == user!.Id);

            if (organization is null)
            {
                // DB-001 (spec 017): la migración AddTenancySchema YA NO siembra la organización
                // (InsertData retirado): la BD fresh migrada llega SIN organizaciones y este runner
                // es su única fuente. El id ESTABLE (1111…-1111…) se fija AQUÍ (antes de crear
                // ninguna hija: la membership lleva OrganizationId al crearse), de modo que
                // DevSeedTenantContext (y DevSeedData.TenantId) coinciden con la org y la
                // comprobación de idempotencia por el filtro global sigue siendo válida.
                var provisioned = Fixedfy.Domain.Identity.Organization.Provision(
                    DevSeedData.OrganizationName,
                    DevSeedData.TenantSlug,
                    null,
                    clock);
                if (provisioned.IsFailure)
                {
                    _logger.LogWarning("Seed de desarrollo: organización no creada ({Code}).", provisioned.Error.Code);
                    return;
                }

                organization = provisioned.Value;

                // El id estable se fija sobre la instancia DETACHED (Entry sin trackear) ANTES del
                // alta: así la PK nace con el valor final y ninguna hija puede capturar un id
                // distinto del definitivo.
                dbContext.Entry(organization).Property(entity => entity.Id).CurrentValue =
                    Fixedfy.Domain.Identity.ValueObjects.OrganizationId.From(DevSeedData.TenantId);
                dbContext.Organizations.Add(organization);
            }

            if (membershipNeeded)
            {
                // El usuario existía pero no pertenece a la organización (p. ej. BD previa a
                // spec 003): la membership la crea la RAÍZ del agregado (hijas solo vía raíz).
                var added = organization.AddMembership(
                    user.Id,
                    Fixedfy.Domain.Identity.ValueObjects.Role.TenantAdmin,
                    Fixedfy.Domain.Identity.ValueObjects.MembershipStatus.Active,
                    passwordChangeRequired: false,
                    clock);
                if (added.IsFailure)
                {
                    _logger.LogWarning("Seed de desarrollo: membership no creada ({Code}).", added.Error.Code);
                    return;
                }
            }

            if (userAdded)
            {
                dbContext.Users.Add(user);
            }

            // (La organización, si se provisionó, ya fue dada de alta con su id estable; la raíz
            // arrastra a sus hijas — colección backing trackeada por EF.)

            // Boundary transaccional único (mismo criterio que el provisioning de spec 003, H3):
            // usuario + organización + membership se confirman en UN solo commit.
            dbContext.SaveChanges();

            _logger.LogInformation(
                "Seed de desarrollo aplicado: tenant={TenantSlug}, admin={AdminEmail}.",
                DevSeedData.TenantSlug,
                DevSeedData.AdminEmail);
        }
        catch (Exception exception)
        {
            // Sin detalles de conexión ni credenciales: tipo y mensaje acotado.
            _logger.LogWarning(
                "Seed de desarrollo no aplicado (BD no disponible: {ExceptionType}).",
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// <see cref="ITenantContext"/> del seed: resuelve SIEMPRE el tenant de desarrollo
    /// (<see cref="DevSeedData.TenantId"/>, constante pública del seed, jamás un valor del
    /// cliente). Permite que la comprobación de idempotencia de las <c>Membership</c> pase por el
    /// filtro global diseñado (que también gobierna la carga de navegaciones) sin
    /// <c>IgnoreQueryFilters</c>: el seed es bootstrap de plataforma, no código de feature.
    /// </summary>
    private sealed class DevSeedTenantContext : Fixedfy.Application.Ports.ITenantContext
    {
        public Guid? TenantId => DevSeedData.TenantId;
    }
}
