using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 008/T3 offline (SQLite sandbox, migración real): los adjuntos de la incidencia —
/// entidad hija <see cref="Attachment"/> mapeada STANDALONE sin relación EF ni FK (integridad
/// lógica, plan §4). Cubre: persistencia vía raíz (<c>Incident.AddAttachment</c> →
/// <c>EfIncidentRepository.SaveChangesAsync</c>) con el ESTAMPADO de las sombras de enlace
/// (<c>IncidentId</c>/<c>OrganizationId</c> SIEMPRE desde la raíz propietaria del tenant —
/// AGENTS §15), la re-carga vía <c>GetAsync</c> (hidratación de la colección privada
/// <c>_attachments</c>, orden DESC por CreatedAt con desempate ordinal por Id), el round-trip
/// de los metadatos, el lookup de descarga (<c>EfAttachmentReader</c>, D5: encontrado / clave
/// ajena o malformada → null sin oráculo), el enriquecimiento del uploader (D8: email por join
/// tenant-scoped; huérfano → ausente del diccionario) y el aislamiento cross-tenant del filtro
/// global de la entidad (propiedad shadow de tenant, filtro declarado en
/// <c>FixedfyDbContext</c>).
/// </summary>
public sealed class AttachmentsSqliteTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Reporter = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---------- Persistencia vía raíz + estampado de sombras ----------

    [Fact]
    public async Task AddAttachment_ViaRoot_PersistsWithShadowsStampedFromOwningRoot()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, tenant) = await SeedIncidentWithAttachmentAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));

        // Lectura RAW del modelo EF con las sombras resueltas (las columnas físicas existen).
        var attachment = await context.Attachments.IgnoreQueryFilters().SingleAsync();

        Assert.Equal(incidentId.Value, context.Entry(attachment).Property<Guid>("IncidentId").CurrentValue);
        Assert.Equal(tenant, context.Entry(attachment).Property<Guid>("OrganizationId").CurrentValue);

        // Round-trip de los metadatos de la hija (D4/D3: clave opaca, nombre saneado, allowlist).
        Assert.Equal("a1b2c3d4e5f6a7b8.pdf", attachment.StorageKey.Value);
        Assert.Equal("informe.pdf", attachment.FileName.Value);
        Assert.Equal(StoredContentType.ApplicationPdf, attachment.ContentType.Value);
        Assert.Equal(2048, attachment.SizeBytes);
        Assert.Equal(Reporter, attachment.UploadedBy.Value);
        Assert.Equal(FixedNow, attachment.CreatedAt);
    }

    // ---------- Re-carga vía GetAsync (hidratación de la raíz) ----------

    [Fact]
    public async Task GetAsync_ReloadsAttachments_InCreatedAtDescendingOrder()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedIncidentAsync(fixture, TenantA);

        // Dos adjuntos con CreatedAt DISTINTOS: el más reciente primero (008 US-3, DESC).
        await using var seedContext = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(seedContext);
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);
        Assert.True(loaded!.AddAttachment(
            "key-old.pdf", "primero.pdf", StoredContentType.ApplicationPdf, 100,
            ActorId.From(Reporter), new TestClock(FixedNow.AddMinutes(1))).IsSuccess);
        Assert.True(loaded.AddAttachment(
            "key-new.pdf", "segundo.pdf", StoredContentType.TextPlain, 200,
            ActorId.From(Reporter), new TestClock(FixedNow.AddMinutes(2))).IsSuccess);
        await repository.SaveChangesAsync();

        var reloaded = await LoadIncidentAsync(fixture, TenantA, incident.Id);

        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded!.Attachments.Count);
        Assert.Equal(
            new[] { "key-new.pdf", "key-old.pdf" },
            reloaded.Attachments.Select(attachment => attachment.StorageKey.Value).ToArray());
        Assert.Equal(
            new[] { FixedNow.AddMinutes(2), FixedNow.AddMinutes(1) },
            reloaded.Attachments.Select(attachment => attachment.CreatedAt).ToArray());
    }

    /// <summary>Colisión de reloj (CreatedAt idéntico): el desempate es ordinal DESC por Id
    /// (determinista, independiente del motor) — el mismo orden que aplica el detalle (US-3).</summary>
    [Fact]
    public async Task GetAsync_SameCreatedAtAttachments_TiebreaksByIdDescending()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedIncidentAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);

        var sameStamp = FixedNow.AddMinutes(1);
        Assert.True(loaded!.AddAttachment(
            "uno.pdf", "uno.pdf", StoredContentType.ApplicationPdf, 100,
            ActorId.From(Reporter), new TestClock(sameStamp)).IsSuccess);
        Assert.True(loaded.AddAttachment(
            "dos.pdf", "dos.pdf", StoredContentType.ApplicationPdf, 100,
            ActorId.From(Reporter), new TestClock(sameStamp)).IsSuccess);
        await repository.SaveChangesAsync();

        var reloaded = await LoadIncidentAsync(fixture, TenantA, incident.Id);

        Assert.NotNull(reloaded);
        var expected = reloaded!.Attachments
            .OrderByDescending(attachment => attachment.Id.Value)
            .Select(attachment => attachment.StorageKey.Value)
            .ToArray();
        Assert.Equal(2, expected.Length);
        Assert.Equal(expected, reloaded.Attachments.Select(attachment => attachment.StorageKey.Value).ToArray());
    }

    [Fact]
    public async Task GetAsync_IncidentWithoutAttachments_ReturnsEmptyCollection()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedIncidentAsync(fixture, TenantA);

        var reloaded = await LoadIncidentAsync(fixture, TenantA, incident.Id);

        Assert.NotNull(reloaded);
        Assert.Empty(reloaded!.Attachments);
    }

    /// <summary>DB-005 (spec 017): doble <c>GetAsync</c> de la MISMA raíz en el MISMO scope
    /// (contexto compartido por petición). La segunda lectura re-lee los adjuntos persistidos
    /// (tracked, mismas instancias) y los hidrataría OTRA VEZ en <c>_attachments</c>; el dedup
    /// por Id del <c>Hydrate</c> evita que la proyección del detalle duplique filas idénticas.</summary>
    [Fact]
    public async Task GetAsync_TwiceInSameScope_DoesNotDuplicateHydratedAttachments()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, tenant) = await SeedIncidentWithAttachmentAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));
        var repository = new EfIncidentRepository(context);

        var first = await repository.GetAsync(incidentId, TicketingOrganizationId.From(tenant));
        Assert.NotNull(first);
        Assert.Single(first!.Attachments);

        var second = await repository.GetAsync(incidentId, TicketingOrganizationId.From(tenant));

        // Identity map: la raíz ya estaba tracked (misma instancia) y la colección NO crece.
        Assert.Same(first, second);
        Assert.Single(second!.Attachments);
        var distinctAttachmentIds = second.Attachments
            .Select(attachment => attachment.Id.Value)
            .Distinct()
            .ToList();
        Assert.Single(distinctAttachmentIds);
        Assert.Equal(second.Attachments.Single().Id.Value, distinctAttachmentIds[0]);
    }

    /// <summary>Comentarios (007) y adjuntos (008) conviven en la MISMA raíz: la re-carga
    /// hidrata AMBAS colecciones privadas sin interferencia.</summary>
    [Fact]
    public async Task GetAsync_ReloadsCommentsAndAttachments_OfSameRoot()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var incident = await SeedIncidentAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var repository = new EfIncidentRepository(context);
        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);
        Assert.True(loaded!.AddComment(
            ActorId.From(Reporter), "Nota de la conversación", isInternal: false,
            new TestClock(FixedNow.AddMinutes(1))).IsSuccess);
        Assert.True(loaded.AddAttachment(
            "combo.pdf", "combo.pdf", StoredContentType.ApplicationPdf, 100,
            ActorId.From(Reporter), new TestClock(FixedNow.AddMinutes(2))).IsSuccess);
        await repository.SaveChangesAsync();

        var reloaded = await LoadIncidentAsync(fixture, TenantA, incident.Id);

        Assert.NotNull(reloaded);
        Assert.Single(reloaded!.Comments);
        Assert.Single(reloaded.Attachments);
    }

    /// <summary>Segundo commit del mismo contexto: las hijas ya trackeadas (Unchanged) NO se
    /// re-alta (sin duplicados) y las NUEVAS creadas tras la carga sí entran estampadas.</summary>
    [Fact]
    public async Task SaveChanges_Twice_DoesNotDuplicatePersistedAttachments()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));

        var incident = await SeedIncidentAsync(fixture, TenantA);
        var repository = new EfIncidentRepository(context);

        var loaded = await repository.GetAsync(incident.Id, TicketingOrganizationId.From(TenantA));
        Assert.NotNull(loaded);
        Assert.True(loaded!.AddAttachment(
            "post-carga.pdf", "post-carga.pdf", StoredContentType.ApplicationPdf, 100,
            ActorId.From(Reporter), new TestClock(FixedNow.AddMinutes(9))).IsSuccess);

        await repository.SaveChangesAsync();
        await repository.SaveChangesAsync(); // segundo commit del MISMO contexto (higiene)

        await using var verify = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Equal(1, await verify.Attachments.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Lookup de descarga (D5/US-2, EfAttachmentReader) ----------

    [Fact]
    public async Task Reader_FindsByKeyWithinTenant_WithOwnerMetadata()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentId, tenant) = await SeedIncidentWithAttachmentAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));
        var download = await new EfAttachmentReader(context).FindAsync(
            tenant, "a1b2c3d4e5f6a7b8.pdf");

        Assert.NotNull(download);
        Assert.Equal(incidentId.Value, download!.IncidentId);
        Assert.Equal("informe.pdf", download.FileName);
        Assert.Equal(StoredContentType.ApplicationPdf, download.ContentType);
        Assert.Equal(2048, download.SizeBytes);
    }

    /// <summary>La clave de OTRO tenant es indistinguible de una inexistente: null en AMBOS
    /// casos (404 uniforme sin oráculo — D5). Barrera doble: contexto de B con parámetro de A
    /// tampoco cruza (fail-closed).</summary>
    [Fact]
    public async Task Reader_CrossTenantKey_ReturnsNull_WithoutOracle()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (_, tenantB) = await SeedIncidentWithAttachmentAsync(fixture, TenantB);

        await using var contextA = fixture.CreateContext(new FakeTenantContext(TenantA));

        // Con el contexto y el parámetro de A: la clave de B no existe PARA A.
        Assert.Null(await new EfAttachmentReader(contextA).FindAsync(TenantA, "a1b2c3d4e5f6a7b8.pdf"));

        // Contexto de B con parámetro de A (doble barrera invertida): tampoco cruza.
        await using var contextB = fixture.CreateContext(new FakeTenantContext(tenantB));
        Assert.Null(await new EfAttachmentReader(contextB).FindAsync(TenantA, "a1b2c3d4e5f6a7b8.pdf"));

        // El dueño (B, su contexto y su parámetro) sí la resuelve.
        Assert.NotNull(await new EfAttachmentReader(contextB).FindAsync(tenantB, "a1b2c3d4e5f6a7b8.pdf"));
    }

    /// <summary>Clave inexistente dentro del tenant y clave MALFORMADA (con separadores,
    /// traversal o vacía): null — el filtro global acota y la igualdad de textura del motor
    /// deja la consulta en cero filas (sin columnas afectadas, sin excepción). Application
    /// valida la forma ANTES de llamar; la barrera aquí es defensiva (fail-closed).</summary>
    [Fact]
    public async Task Reader_UnknownOrMalformedKey_ReturnsNull()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        await SeedIncidentWithAttachmentAsync(fixture, TenantA);

        await using var context = fixture.CreateContext(new FakeTenantContext(TenantA));
        var reader = new EfAttachmentReader(context);

        Assert.Null(await reader.FindAsync(TenantA, "no-existe.pdf"));
        Assert.Null(await reader.FindAsync(TenantA, "../traversal.pdf"));
        Assert.Null(await reader.FindAsync(TenantA, "con/separador.pdf"));
        Assert.Null(await reader.FindAsync(TenantA, string.Empty));
    }

    // ---------- Enriquecimiento del uploader (D8/US-3) ----------

    /// <summary>El uploader del adjunto cargado de la raíz se resuelve por join
    /// Memberships×Users del PROPIO tenant (lote: el email alimenta uploaded-by-email).</summary>
    [Fact]
    public async Task Enricher_ResolvesAttachmentUploaderEmail_WithinTenant()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (tenant, context, email) = await SeedTenantWithMembershipAsync(fixture, "reporter@fixedfy.test");
        try
        {
            // La colección de adjuntos se hidrata vía GetAsync de la raíz (query cruda NO
            // rellena el campo privado): el lote llega cargado como en el detalle real.
            var incidentId = await context.Incidents.Select(incident => incident.Id).SingleAsync();
            var incident = await new EfIncidentRepository(context).GetAsync(
                incidentId, TicketingOrganizationId.From(tenant));
            Assert.NotNull(incident);
            Assert.Single(incident!.Attachments);

            var enrichment = await new EfIncidentReadEnricher(context)
                .EnrichAsync(TicketingOrganizationId.From(tenant), [incident]);

            Assert.Equal(
                email,
                enrichment.UserEmails.GetValueOrDefault(incident.Attachments.Single().UploadedBy.Value));
        }
        finally
        {
            await context.DisposeAsync();
        }
    }

    /// <summary>Uploader HUÉRFANO (sin membership en el tenant): NO aparece en el diccionario —
    /// Application muestra cadena vacía, sin oráculo cross-tenant (contrato del puerto).</summary>
    [Fact]
    public async Task Enricher_OrphanUploader_IsNotResolved()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (tenant, context, _) = await SeedTenantWithMembershipAsync(fixture, "reporter@fixedfy.test");
        try
        {
            var incident = await context.Incidents.SingleAsync();
            var orphanUploader = Guid.NewGuid();
            Assert.True(incident.AddAttachment(
                "huerfano.pdf", "huerfano.pdf", StoredContentType.ApplicationPdf, 100,
                ActorId.From(orphanUploader), new TestClock(FixedNow.AddMinutes(1))).IsSuccess);
            await new EfIncidentRepository(context).SaveChangesAsync();

            var reloaded = await LoadIncidentAsync(fixture, tenant, incident.Id);
            Assert.NotNull(reloaded);
            Assert.Equal(2, reloaded!.Attachments.Count);

            var enrichment = await new EfIncidentReadEnricher(context)
                .EnrichAsync(TicketingOrganizationId.From(tenant), [reloaded]);

            Assert.False(enrichment.UserEmails.ContainsKey(orphanUploader));
        }
        finally
        {
            await context.DisposeAsync();
        }
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    /// <summary>El filtro global de la entidad hija (propiedad SHADOW de tenant) acota TODA
    /// lectura: con el contexto del tenant A, los adjuntos de B son invisibles (cero filas,
    /// jamás «todas»); el dueño los ve. <see langword="null"/> de raíz ajena vía GetAsync.</summary>
    [Fact]
    public async Task Attachments_CrossTenant_AreInvisibleWithoutOracle()
    {
        await using var fixture = LifecycleSqliteFixture.Create();
        var (incidentOfB, tenantB) = await SeedIncidentWithAttachmentAsync(fixture, TenantB);

        // Contexto del tenant A: el filtro global de Attachments pliega a cero filas.
        await using var contextA = fixture.CreateContext(new FakeTenantContext(TenantA));
        Assert.Empty(await contextA.Attachments.ToListAsync());

        // El repositorio de A NO ve la raíz de B (misma respuesta que inexistente: sin oráculo).
        Assert.Null(await new EfIncidentRepository(contextA).GetAsync(
            incidentOfB, TicketingOrganizationId.From(TenantA)));

        // El contexto del dueño (B) sí ve su adjunto.
        await using var contextB = fixture.CreateContext(new FakeTenantContext(tenantB));
        var repositoryB = new EfIncidentRepository(contextB);
        var loaded = await repositoryB.GetAsync(
            incidentOfB, TicketingOrganizationId.From(tenantB));

        Assert.NotNull(loaded);
        Assert.Single(loaded!.Attachments);
    }

    // ---------- helpers ----------

    private static async Task<Fixedfy.Domain.Ticketing.Incident> SeedIncidentAsync(
        LifecycleSqliteFixture fixture, Guid tenant)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);

        var category = Category.Create(
            TicketingOrganizationId.From(tenant), "Redes", null, new TestClock(FixedNow)).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(tenant), "Crítica", 4, new TestClock(FixedNow)).Value;
        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        await seedContext.SaveChangesAsync();

        var incident = Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(Reporter),
            new TestClock(FixedNow)).Value;

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return incident;
    }

    /// <summary>Siembra un incidente del tenant con UN adjunto persistido vía raíz.</summary>
    private static async Task<(IncidentId IncidentId, Guid Tenant)> SeedIncidentWithAttachmentAsync(
        LifecycleSqliteFixture fixture, Guid tenant)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);

        var category = Category.Create(
            TicketingOrganizationId.From(tenant), "Redes", null, new TestClock(FixedNow)).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(tenant), "Crítica", 4, new TestClock(FixedNow)).Value;
        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        await seedContext.SaveChangesAsync();

        var incident = Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(Reporter),
            new TestClock(FixedNow)).Value;

        Assert.True(incident.AddAttachment(
            "a1b2c3d4e5f6a7b8.pdf", "informe.pdf", StoredContentType.ApplicationPdf, 2048,
            ActorId.From(Reporter), new TestClock(FixedNow)).IsSuccess);

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();
        return (incident.Id, tenant);
    }

    /// <summary>Siembra un tenant REAL (organización 003, usuario con membership activa) y UN
    /// incidente del tenant CON UN adjunto subido por el usuario. Devuelve el id de la
    /// organización sembrada, un contexto CON ESE tenant resuelto y el email sembrado.</summary>
    private static async Task<(Guid TenantId, FixedfyDbContext Context, string Email)>
        SeedTenantWithMembershipAsync(LifecycleSqliteFixture fixture, string email)
    {
        await using var seedContext = fixture.CreateContext(NullTenantContext.Instance);

        var organization = Organization.Provision(
            "Org adjuntos", $"org-att-{Guid.NewGuid():N}", null, new TestClock(FixedNow)).Value;
        var tenant = organization.Id.Value;

        var category = Category.Create(
            TicketingOrganizationId.From(tenant), "Redes", null, new TestClock(FixedNow)).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(tenant), "Crítica", 4, new TestClock(FixedNow)).Value;

        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            new TestClock(FixedNow)).Value;
        Assert.True(organization.AddMembership(
            user.Id,
            Role.Reporter,
            MembershipStatus.Active,
            passwordChangeRequired: false,
            new TestClock(FixedNow)).IsSuccess);

        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        seedContext.Users.Add(user);
        seedContext.Organizations.Add(organization);
        await seedContext.SaveChangesAsync();

        var incident = Incident.Create(
            TicketingOrganizationId.From(tenant),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(user.Id.Value),
            new TestClock(FixedNow)).Value;
        Assert.True(incident.AddAttachment(
            "a1b2c3d4e5f6a7b8.pdf", "informe.pdf", StoredContentType.ApplicationPdf, 2048,
            ActorId.From(user.Id.Value), new TestClock(FixedNow)).IsSuccess);

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();

        var queryContext = fixture.CreateContext(new FakeTenantContext(tenant));
        return (tenant, queryContext, email);
    }

    private static async Task<Fixedfy.Domain.Ticketing.Incident?> LoadIncidentAsync(
        LifecycleSqliteFixture fixture,
        Guid tenant,
        IncidentId incidentId)
    {
        await using var context = fixture.CreateContext(new FakeTenantContext(tenant));
        return await new EfIncidentRepository(context).GetAsync(
            incidentId, TicketingOrganizationId.From(tenant));
    }

    private sealed class FakeTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
