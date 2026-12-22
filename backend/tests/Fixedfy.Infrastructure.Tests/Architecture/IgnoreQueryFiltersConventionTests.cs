using System.Text.RegularExpressions;

namespace Fixedfy.Infrastructure.Tests.Architecture;

/// <summary>
/// Escáner estático de <c>IgnoreQueryFilters</c> (spec 003, H1/design §2.9): el escape del filtro
/// global multi-tenant queda PROHIBIDO para código de feature (AGENTS.md §15: el filtro global no
/// es la única defensa) y solo se admite en las <b>rutas de plataforma</b> documentadas, exentas
/// POR NOMBRE DE TIPO COMPLETO. El escáner trabaja sobre el TEXTO de los <c>.cs</c> de
/// <c>backend/src</c> (patrón de <c>LayerPurityScanner</c>, sin Roslyn) y T6 lo extenderá al resto
/// de la batería de convención.
/// </summary>
/// <remarks>
/// Limitaciones aceptadas: se ignoran los comentarios (la documentación de esta regla no produce
/// falsos positivos) y un <c>//</c> dentro de una cadena puede recortar la línea; es una red de
/// seguridad determinista, no la única defensa.
/// </remarks>
internal static class IgnoreQueryFiltersScanner
{
    /// <summary>Un fichero <c>.cs</c> leído del árbol de código fuente.</summary>
    internal sealed record SourceFile(string Path, string Content);

    /// <summary>Uso prohibido de <c>IgnoreQueryFilters</c>, con su tipo completo y línea.</summary>
    internal sealed record Violation(string FilePath, string TypeFullName, int LineNumber);

    /// <summary>
    /// Allowlist H1: rutas de plataforma que resuelven membership PRE-autenticación (sin contexto
    /// de tenant; el filtro global con contexto nulo devolvería 0 filas y bloquearía el login
    /// legítimo) y lecturas de plataforma de la spec 004 que necesitan ver filas de TODOS los
    /// tenant del titular/trabajo de fondo (export RGPD por actor, job de retención, DELETE /me).
    /// Solo entra lo que existe y está documentado en el código con su justificación.
    /// NOTA PARA T6: <c>DevSeedRunner</c> no usa el patrón (su contexto resuelve el tenant del
    /// seed); si un futuro camino de plataforma lo necesitara, añadir su FQN aquí CON comentario
    /// justificativo en el código y test que verifique la exención.
    /// </summary>
    internal static readonly IReadOnlySet<string> Allowlist = new HashSet<string>(StringComparer.Ordinal)
    {
        // Spec 003: resolución de membership pre-autenticación (login/refresh/cambio de contraseña).
        "Fixedfy.Infrastructure.Identity.DefaultMembershipResolver",

        // Spec 004 (H-16/S-02): export RGPD del trail propio por ActorId — el filtro de
        // AuditLogs es por TENANT y el export del titular cubre todos sus tenant históricos.
        "Fixedfy.Infrastructure.Identity.EfAuditLogReader",

        // Spec 004 (H-07/H-08/H-10): job de retención (sin contexto de tenant) y DELETE /me
        // (todas las organizaciones del titular) — candidatos, estados y raíces para mutar vía
        // la raíz con el invariante de último admin sobre el conjunto completo.
        "Fixedfy.Infrastructure.Persistence.Repositories.RetentionCandidateStore",

        // Spec 009 (T2, US-3): cola de lectura CROSS-TENANT de notificaciones de email
        // pendientes — la consume el JOB de entrega del sistema (actor técnico sin tenant de
        // petición, mismo perfil que el job de retención de 004). Solo lectura DETACHED de
        // filas sin PII (Email+Pending, Guids + reference); TODA ESCRITURA del job va por un
        // contexto POR FILA con el tenant resuelto desde la propia fila (filtro global +
        // TenantWriteInterceptor intactos — ver doc de PendingEmailDeliveryQueue).
        "Fixedfy.Infrastructure.Persistence.Repositories.PendingEmailDeliveryQueue",
    };

    private static readonly Regex BlockComment = new(
        @"/\*.*?\*/",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex LineComment = new(
        @"//.*",
        RegexOptions.CultureInvariant);

    private static readonly Regex NamespaceRegex = new(
        @"^\s*namespace\s+(?<name>[\w.]+)\s*;",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex TypeDeclarationRegex = new(
        @"^\s*(?:sealed\s+|partial\s+|abstract\s+|internal\s+|public\s+|private\s+|protected\s+)*(?:class|struct|record)\s+(?<name>\w+)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex UsageRegex = new(
        @"\bIgnoreQueryFilters\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>Proyectos analizados (todo src; el patrón está prohibido en cualquier capa).</summary>
    internal static readonly string[] ScannedProjects =
    [
        "Fixedfy.Domain",
        "Fixedfy.Domain.Identity",
        "Fixedfy.Application",
        "Fixedfy.Application.Identity",
        "Fixedfy.Infrastructure",
        "Fixedfy.Api",
    ];

    /// <summary>
    /// Analiza el contenido de un fichero y devuelve cada uso de <c>IgnoreQueryFilters</c> cuyo
    /// tipo envolvente (namespace + declaración más cercana hacia atrás) no esté en la allowlist.
    /// </summary>
    internal static IReadOnlyList<Violation> Analyze(string filePath, string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        // Comentarios fuera (conserva numeración de líneas reemplazándolos por saltos).
        var code = LineComment.Replace(BlockComment.Replace(content, string.Empty), string.Empty);
        var lines = code.Split('\n');

        var namespaceName = NamespaceRegex.Match(content) is { Success: true } namespaceMatch
            ? namespaceMatch.Groups["name"].Value
            : string.Empty;

        var typeDeclarations = TypeDeclarationRegex.Matches(content)
            .Cast<Match>()
            .Select(match => (Line: ContentLine(content, match.Index), Name: match.Groups["name"].Value))
            .OrderBy(declaration => declaration.Line)
            .ToList();

        var violations = new List<Violation>();
        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            if (!UsageRegex.IsMatch(lines[lineIndex]))
            {
                continue;
            }

            // Tipo envolvente: la declaración más cercana HACIA ATRÁS desde la línea del uso.
            var enclosingType = typeDeclarations
                .LastOrDefault(declaration => declaration.Line <= lineIndex + 1);

            var fullName = enclosingType.Name is null
                ? namespaceName
                : $"{namespaceName}.{enclosingType.Name}";

            if (!Allowlist.Contains(fullName))
            {
                violations.Add(new Violation(filePath, fullName, lineIndex + 1));
            }
        }

        return violations;
    }

    /// <summary>
    /// Localiza la raíz del monorepo (<c>Fixedfy.sln</c>) y reúne los <c>.cs</c> de los proyectos
    /// de <c>src/</c>, excluyendo <c>bin/</c> y <c>obj/</c>.
    /// </summary>
    internal static IReadOnlyList<SourceFile> CollectSources()
    {
        var backendRoot = FindBackendRoot();
        var separator = Path.DirectorySeparatorChar;
        var sources = new List<SourceFile>();

        foreach (var project in ScannedProjects)
        {
            var projectDirectory = Path.Combine(backendRoot, "src", project);
            if (!Directory.Exists(projectDirectory))
            {
                throw new DirectoryNotFoundException($"No existe el proyecto analizado: '{projectDirectory}'.");
            }

            var files = Directory
                .EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
                               && !path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal);

            foreach (var file in files)
            {
                sources.Add(new SourceFile(file, File.ReadAllText(file)));
            }
        }

        return sources;
    }

    private static string FindBackendRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Fixedfy.sln")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            $"No se encontró 'Fixedfy.sln' subiendo desde '{AppContext.BaseDirectory}'; " +
            "el escáner de IgnoreQueryFilters necesita el árbol de código fuente (monorepo).");
    }

    /// <summary>Índice de línea (1-based) de una posición del contenido.</summary>
    private static int ContentLine(string content, int position)
    {
        var line = 1;
        for (var index = 0; index < position && index < content.Length; index++)
        {
            if (content[index] == '\n')
            {
                line++;
            }
        }

        return line;
    }
}

/// <summary>
/// Test de convención (spec 003, US-7/H1): falla si una query de feature usa
/// <c>IgnoreQueryFilters</c> fuera de la allowlist por nombre de tipo completo. T6 extiende esta
/// batería; el mecanismo (allowlist + escáner de texto) queda definido aquí.
/// </summary>
public sealed class IgnoreQueryFiltersConventionTests
{
    [Fact]
    public void Scanner_SrcTree_OnlyPlatformResolverUsesIgnoreQueryFilters()
    {
        var violations = new List<IgnoreQueryFiltersScanner.Violation>();
        foreach (var source in IgnoreQueryFiltersScanner.CollectSources())
        {
            violations.AddRange(IgnoreQueryFiltersScanner.Analyze(source.Path, source.Content));
        }

        Assert.True(
            violations.Count == 0,
            "el escape del filtro global multi-tenant solo está exento para las rutas de plataforma " +
            $"de la allowlist H1 ({string.Join(", ", IgnoreQueryFiltersScanner.Allowlist)}); " +
            $"usos detectados: {string.Join("; ", violations.Select(v => $"{v.FilePath}:{v.LineNumber} ({v.TypeFullName})"))}");
    }

    [Fact]
    public void Scanner_FeatureCodeUsage_IsFlaggedWithFullTypeName()
    {
        const string featureCode = """
            using Microsoft.EntityFrameworkCore;

            namespace Fixedfy.Infrastructure.Persistence.Repositories;

            /// Un comentario que menciona IgnoreQueryFilters NO cuenta (se ignoran comentarios).
            public sealed class EfFakeFeatureRepository
            {
                public void Query() => db.FakeIncidents.IgnoreQueryFilters().ToList();
            }
            """;

        var violations = IgnoreQueryFiltersScanner.Analyze(
            "EfFakeFeatureRepository.cs", featureCode);

        var violation = Assert.Single(violations);
        Assert.Equal("Fixedfy.Infrastructure.Persistence.Repositories.EfFakeFeatureRepository", violation.TypeFullName);
        Assert.True(violation.LineNumber > 0);
    }

    [Fact]
    public void Scanner_AllowlistedPlatformResolver_IsExempt()
    {
        const string platformCode = """
            namespace Fixedfy.Infrastructure.Identity;

            public sealed class DefaultMembershipResolver
            {
                // IgnoreQueryFilters EXENTO (H1): ruta de plataforma pre-autenticación.
                public void Resolve() => db.Memberships.IgnoreQueryFilters().ToList();
            }
            """;

        Assert.Empty(IgnoreQueryFiltersScanner.Analyze("DefaultMembershipResolver.cs", platformCode));
    }

    [Fact]
    public void Scanner_UnknownTypeUsage_IsFlaggedEvenInsideNamespace()
    {
        const string anonymousCode = """
            namespace Fixedfy.Api.Middleware;

            public sealed class TenantGuard
            {
                public void Bypass() => context.Set<object>().IgnoreQueryFilters();
            }
            """;

        var violation = Assert.Single(
            IgnoreQueryFiltersScanner.Analyze("TenantGuard.cs", anonymousCode));

        Assert.Equal("Fixedfy.Api.Middleware.TenantGuard", violation.TypeFullName);
    }

    // ---------- T6 (H1): la exención es POR NOMBRE DE TIPO COMPLETO, nunca global ----------

    /// <summary>H1: la exención NO es por namespace — un tipo DISTINTO en el MISMO namespace de
    /// plataforma (<c>Fixedfy.Infrastructure.Identity</c>) queda marcado.</summary>
    [Fact]
    public void Scanner_PlatformNamespaceButDifferentType_IsFlagged()
    {
        const string siblingCode = """
            namespace Fixedfy.Infrastructure.Identity;

            public sealed class FakeSiblingResolver
            {
                public void Query() => db.Memberships.IgnoreQueryFilters().ToList();
            }
            """;

        var violation = Assert.Single(
            IgnoreQueryFiltersScanner.Analyze("FakeSiblingResolver.cs", siblingCode));

        Assert.Equal(
            "Fixedfy.Infrastructure.Identity.FakeSiblingResolver",
            violation.TypeFullName);
    }

    /// <summary>H1: la exención NO es por nombre corto — la MISMA clase en otro namespace no
    /// hereda la exención (coincidencia exige el FQN completo).</summary>
    [Fact]
    public void Scanner_SameShortNameInDifferentNamespace_IsFlagged()
    {
        const string impostorCode = """
            namespace Fixedfy.Infrastructure.Persistence.Repositories;

            public sealed class DefaultMembershipResolver
            {
                public void Query() => db.Memberships.IgnoreQueryFilters().ToList();
            }
            """;

        var violation = Assert.Single(
            IgnoreQueryFiltersScanner.Analyze("DefaultMembershipResolver.cs", impostorCode));

        Assert.Equal(
            "Fixedfy.Infrastructure.Persistence.Repositories.DefaultMembershipResolver",
            violation.TypeFullName);
    }

    /// <summary>H1: la allowlist refleja los TIPOS REALES de plataforma — contiene el FQN del
    /// resolver exento (<c>IMembershipResolver</c>) y NO contiene al resolver de permisos
    /// (<c>IMembershipPermissionsResolver</c>), que respeta el filtro global por diseño
    /// (post-autenticación) y no necesita exención.</summary>
    [Fact]
    public void Allowlist_ReflectsRealPlatformResolverTypeNames()
    {
        Assert.Contains(
            "Fixedfy.Infrastructure.Identity.DefaultMembershipResolver",
            IgnoreQueryFiltersScanner.Allowlist);

        Assert.DoesNotContain(
            "Fixedfy.Infrastructure.Persistence.Repositories.EfMembershipPermissionsResolver",
            IgnoreQueryFiltersScanner.Allowlist);
    }

    /// <summary>H1: test guardián de la exención del lector de auditoría de 004 (US-6/S-02). Si
    /// la entrada se pierde, el escáner marcaría la ruta de plataforma legítima como violación y
    /// el export RGPD se rompería (0 filas con contexto de tenant ajeno). Falla si la allowlist
    /// pierde la entrada (patrón de 003).</summary>
    [Fact]
    public void Allowlist_ContainsAuditLogReaderEntry()
    {
        Assert.Contains(
            "Fixedfy.Infrastructure.Identity.EfAuditLogReader",
            IgnoreQueryFiltersScanner.Allowlist);
    }

    /// <summary>H1: test guardián de la exención del almacén de candidatos de retención de 004
    /// (US-7/US-8/H-10). Falla si la allowlist pierde la entrada.</summary>
    [Fact]
    public void Allowlist_ContainsRetentionCandidateStoreEntry()
    {
        Assert.Contains(
            "Fixedfy.Infrastructure.Persistence.Repositories.RetentionCandidateStore",
            IgnoreQueryFiltersScanner.Allowlist);
    }

    /// <summary>H1: test guardián de la exención de la cola de entrega de email de 009 (US-3/T2).
    /// La única lectura cross-tenant del contexto Notification: job del SISTEMA, filas sin PII;
    /// falla si la allowlist pierde la entrada (el job de entrega quedaría bloqueado).</summary>
    [Fact]
    public void Allowlist_ContainsPendingEmailDeliveryQueueEntry()
    {
        Assert.Contains(
            "Fixedfy.Infrastructure.Persistence.Repositories.PendingEmailDeliveryQueue",
            IgnoreQueryFiltersScanner.Allowlist);
    }

    /// <summary>H1: el resolver de permisos REAL (<c>EfMembershipPermissionsResolver</c>) no usa
    /// el patrón en su fuente — consulta con el filtro global y filtro explícito por tenant;
    /// su exención NO existe porque no es necesaria.</summary>
    [Fact]
    public void RealPermissionsResolverSource_DoesNotUseIgnoreQueryFilters()
    {
        var permissionsResolverSource = Assert.Single(
            IgnoreQueryFiltersScanner.CollectSources(),
            source => source.Path.EndsWith(
                "EfMembershipPermissionsResolver.cs",
                StringComparison.OrdinalIgnoreCase));

        Assert.DoesNotContain("IgnoreQueryFilters(", permissionsResolverSource.Content, StringComparison.Ordinal);
        Assert.Empty(IgnoreQueryFiltersScanner.Analyze(
            permissionsResolverSource.Path, permissionsResolverSource.Content));
    }
}
