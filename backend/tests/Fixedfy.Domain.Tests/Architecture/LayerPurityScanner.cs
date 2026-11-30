using System.Text.RegularExpressions;

namespace Fixedfy.Domain.Tests.Architecture;

/// <summary>
/// Analizador estático de pureza de capas (spec delta <c>data-platform</c>, "Pureza de capas frente
/// al motor"; tarea 3.1). Trabajos sobre el TEXTO de los <c>.cs</c> de <c>Fixedfy.Domain</c> y
/// <c>Fixedfy.Application</c>: ni tipos de EF Core / ASP.NET Core, ni SQL específico de motor.
/// </summary>
/// <remarks>
/// <para>
/// Es un guard determinista y barato (sin dependencias de analizador externo): la barrera real la
/// aporta el build, porque Domain/Application no referencian esos paquetes y por tanto un `using`
/// sería ya un error de compilación. Este scanner cubre lo que el compile NO ve: SQL crudo escrito
/// dentro de cadenas en las capas internas (AGENTS.md §2 y §15: nada de <c>ILIKE</c>/<c>TOP</c>/
/// <c>FOR SYSTEM_TIME</c> fuera de Infrastructure).
/// </para>
/// <para>
/// Limitaciones conocidas y aceptadas: se ignoran los comentarios (así la documentación de esta
/// propia regla no produce falsos positivos) y un <c>//</c> dentro de una cadena puede recortar el
/// resto de esa línea antes de analizarla. Por eso el analizador es una red de seguridad, no la
/// única defensa.
/// </para>
/// </remarks>
internal static class LayerPurityScanner
{
    /// <summary>Un fichero <c>.cs</c> leído del árbol de código fuente.</summary>
    internal readonly record struct SourceFile(string Path, string Content);

    /// <summary>Patrón prohibido detectado, con su ubicación legible.</summary>
    internal readonly record struct Violation(string FilePath, int LineNumber, string RuleId, string MatchedText);

    /// <summary>Proyectos internos que deben permanecer puros frente al motor.</summary>
    internal static readonly string[] ScannedProjects = ["Fixedfy.Domain", "Fixedfy.Application"];

    private static readonly (string RuleId, string Pattern)[] Rules =
    [
        ("ef-core-type", @"Microsoft\.EntityFrameworkCore"),
        ("dbcontext-type", @"\bDbContext\b"),
        ("aspnet-core-type", @"Microsoft\.AspNetCore"),
        ("engine-sql-ilike", @"\bILIKE\b"),
        ("engine-sql-temporal", @"\bFOR\s+SYSTEM_TIME\b"),
        ("engine-sql-top-hint", @"\bTOP\s*\("),
    ];

    private static readonly Regex BlockComment = new(
        @"/\*.*?\*/",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex LineComment = new(
        @"//.*",
        RegexOptions.CultureInvariant);

    private static readonly Regex[] CompiledRules =
        Rules.Select(rule => new Regex(rule.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .ToArray();

    /// <summary>
    /// Analiza el contenido de un fichero y devuelve cada coincidencia con su línea (1-based).
    /// </summary>
    internal static IReadOnlyList<Violation> Analyze(string filePath, string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var code = StripComments(content);
        var lines = code.Split('\n');
        var violations = new List<Violation>();

        for (var ruleIndex = 0; ruleIndex < Rules.Length; ruleIndex++)
        {
            for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                var match = CompiledRules[ruleIndex].Match(lines[lineIndex]);
                if (match.Success)
                {
                    violations.Add(new Violation(filePath, lineIndex + 1, Rules[ruleIndex].RuleId, match.Value));
                }
            }
        }

        return violations;
    }

    /// <summary>
    /// Localiza la raíz del área <c>backend/</c> subiendo desde el directorio del ensamblado de
    /// pruebas hasta encontrar <c>Fixedfy.sln</c>. Así el test no depende de la ruta de checkout
    /// ni del directorio de trabajo del corredor de pruebas.
    /// </summary>
    internal static string FindBackendRoot()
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
            "el analizador de capas necesita el árbol de código fuente (monorepo) presente.");
    }

    /// <summary>
    /// Reúne los <c>.cs</c> de los proyectos indicados bajo <c>src/</c>, excluyendo <c>bin/</c> y
    /// <c>obj/</c> (generados, recursos y ensambladores).
    /// </summary>
    internal static IReadOnlyList<SourceFile> CollectSources(string backendRoot)
    {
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

    /// <summary>
    /// Elimina comentarios conservando la numeración de líneas (se reemplazan por saltos).
    /// </summary>
    internal static string StripComments(string content)
    {
        // Se sustituyen por saltos de línea para conservar la numeración original de las violaciones.
        var withoutBlocks = BlockComment.Replace(content, match =>
            new string('\n', match.Value.Count(character => character == '\n')));

        return LineComment.Replace(withoutBlocks, string.Empty);
    }
}
