namespace Fixedfy.Domain.Tests.Architecture;

/// <summary>
/// Spec delta <c>data-platform</c> — "Pureza de capas frente al motor" / AGENTS.md §2 y §4
/// (tarea 3.1). Domain y Application no pueden contener SQL de motor ni dependencias de EF Core o
/// ASP.NET Core; el acceso a datos queda tras interfaces implementadas en Infrastructure.
/// </summary>
public sealed class LayerPurityTests
{
    [Fact]
    public void DomainApplication_NoEngineSql_NoDbContext()
    {
        var sources = LayerPurityScanner.CollectSources(LayerPurityScanner.FindBackendRoot());

        // Red de seguridad no vacía: CollectSources ya exige que ambos directorios src/* existan, y
        // aquí se verifica que el análisis real tuvo material. (Fixedfy.Domain está vacío en esta
        // fase: su pureza es cierta por construcción y no debe simular un escaneo en verde.)
        Assert.True(
            sources.Count > 0,
            $"El analizador no encontró ficheros .cs en {LayerPurityScanner.FindBackendRoot()}\\src: escaneo vacío.");

        var violations = sources
            .SelectMany(source => LayerPurityScanner.Analyze(source.Path, source.Content))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"SQL de motor o dependencias prohibidas en Domain/Application:{Environment.NewLine}" +
            string.Join(Environment.NewLine, violations.Select(violation =>
                $"  {violation.RuleId} en {violation.FilePath}:{violation.LineNumber} → «{violation.MatchedText}»")));
    }

    /// <summary>
    /// Prueba positiva exigida por la tarea 3.1: el analizador detecta cada muestra prohibida.
    /// Sin ella, un fallo de la regla 1 (p. ej. regex roto) daría un FALSO VERDE permanente.
    /// </summary>
    [Theory]
    [InlineData("ef-core-type", "using Microsoft.EntityFrameworkCore;")]
    [InlineData("dbcontext-type", "public sealed class Reader(DbContext context) { }")]
    [InlineData("aspnet-core-type", "using Microsoft.AspNetCore.Http;")]
    [InlineData("engine-sql-ilike", "var sql = \"SELECT id FROM t WHERE name ILIKE 'x'\";")]
    [InlineData("engine-sql-temporal", "var sql = \"SELECT id FROM t FOR SYSTEM_TIME ALL\";")]
    [InlineData("engine-sql-top-hint", "var sql = \"SELECT TOP(10) id FROM t\";")]
    public void LayerPurityScanner_SampleViolation_AreDetected(string expectedRuleId, string sampleCode)
    {
        var violations = LayerPurityScanner.Analyze("Sample.cs", sampleCode);

        Assert.Contains(expectedRuleId, violations.Select(violation => violation.RuleId));
    }

    [Fact]
    public void LayerPurityScanner_MentionsInsideComments_AreNotViolations()
    {
        var sampleCode =
            "// Esta capa no usa ILIKE ni TOP(10) ni DbContext.\n" +
            "/* Tampoco Microsoft.EntityFrameworkCore ni FOR SYSTEM_TIME. */\n" +
            "namespace Fixedfy.Application.Ports;";

        var violations = LayerPurityScanner.Analyze("Sample.cs", sampleCode);

        Assert.Empty(violations);
    }
}
