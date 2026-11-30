using System.Text.RegularExpressions;

namespace Fixedfy.Domain.Tests.Architecture;

/// <summary>
/// Guard arquitectónico <c>Ticketing_NoBillingReference</c> (tarea 4.1, delta <c>quota-guard</c>
/// "Puerto de cuotas desacoplado", escenario "Sin referencias cruzadas"; AGENTS.md §2 y §6): ningún
/// código de Ticketing (Domain/Application) puede referenciar Billing — solo el puerto
/// <c>IQuotaGuard</c> y eventos de dominio. Patrón calcado de <see cref="LayerPurityScanner"/>
/// (análisis textual del árbol real + detección probada con muestras para impedir verde-vacuo).
/// </summary>
/// <remarks>
/// El token prohibido es <c>billing</c> (insensible a mayúsculas) fuera de comentarios: caza
/// <c>Fixedfy…Billing…</c>, <c>IBillingProvider</c>, <c>MockBillingProvider</c> y variables
/// (<c>billingClient</c>). Los caminos legítimos (<c>IQuotaGuard</c>,
/// <c>QuotaExceededException</c>, eventos <c>Quota*</c>) no contienen el token, así que el
/// allowlist del delta se cumple por construcción.
/// </remarks>
internal static class TicketingBillingBoundaryScanner
{
    internal readonly record struct SourceFile(string Path, string Content);

    internal readonly record struct Violation(string FilePath, int LineNumber, string MatchedText);

    /// <summary>Proyectos internos donde puede vivir código de Ticketing en las capas puras.</summary>
    internal static readonly string[] ScannedProjects = ["Fixedfy.Domain", "Fixedfy.Application"];

    private static readonly Regex BillingToken = new(
        "billing",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TicketingNamespace = new(
        @"^\s*namespace\s+[A-Za-z0-9_.]*Ticketing[A-Za-z0-9_.]*",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>
    /// Un fichero es código de Ticketing si vive bajo un directorio <c>Ticketing</c> (incluidos
    /// futuros proyectos <c>src/*Ticketing*</c>) o declara un namespace con el segmento
    /// <c>Ticketing</c>: la convención del monorepo (carpeta == namespace).
    /// </summary>
    internal static bool IsTicketingCode(SourceFile file)
    {
        var separator = Path.DirectorySeparatorChar;
        if (file.Path.Contains($"{separator}Ticketing{separator}", StringComparison.OrdinalIgnoreCase)
            || file.Path.Contains($"{separator}Ticketing.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return TicketingNamespace.IsMatch(file.Content);
    }

    /// <summary>Reúne los .cs de Ticketing existentes bajo <c>src/</c> (puede ser vacío en P1).</summary>
    internal static IReadOnlyList<SourceFile> CollectTicketingSources(string backendRoot)
    {
        var srcRoot = Path.Combine(backendRoot, "src");
        if (!Directory.Exists(srcRoot))
        {
            throw new DirectoryNotFoundException($"No existe el árbol de código: '{srcRoot}'.");
        }

        // Proyectos analizados: los de capa fijos + cualquier futuro proyecto con Ticketing en el
        // nombre (p. ej. un hipotético Fixedfy.Domain.Ticketing), excluyendo bin/obj.
        var projectDirectories = ScannedProjects
            .Select(project => Path.Combine(srcRoot, project))
            .Concat(Directory.EnumerateDirectories(srcRoot)
                .Where(directory => Path.GetFileName(directory).Contains("Ticketing", StringComparison.OrdinalIgnoreCase)))
            .Where(Directory.Exists);

        var separator2 = Path.DirectorySeparatorChar;
        var sources = new List<SourceFile>();

        foreach (var projectDirectory in projectDirectories)
        {
            foreach (var path in Directory
                         .EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
                         .Where(path => !path.Contains($"{separator2}bin{separator2}", StringComparison.OrdinalIgnoreCase)
                                        && !path.Contains($"{separator2}obj{separator2}", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                var file = new SourceFile(path, File.ReadAllText(path));
                if (IsTicketingCode(file))
                {
                    sources.Add(file);
                }
            }
        }

        return sources;
    }

    /// <summary>Cada coincidencia <c>billing</c> en código (no comentarios) del fichero dado.</summary>
    internal static IReadOnlyList<Violation> Analyze(string filePath, string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var code = LayerPurityScanner.StripComments(content);
        var lines = code.Split('\n');
        var violations = new List<Violation>();

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var match = BillingToken.Match(lines[lineIndex]);
            if (match.Success)
            {
                violations.Add(new Violation(filePath, lineIndex + 1, match.Value));
            }
        }

        return violations;
    }
}
