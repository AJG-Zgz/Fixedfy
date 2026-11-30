namespace Fixedfy.Domain.Tests.Architecture;

/// <summary>
/// Tarea 4.1 — test de arquitectura <c>Ticketing_NoBillingReference</c> (delta <c>quota-guard</c>
/// "Sin referencias cruzadas"; AGENTS.md §2: Ticketing jamás referencia Billing, solo
/// <c>IQuotaGuard</c> + eventos de dominio).
/// </summary>
/// <remarks>
/// HONESTIDAD DEL ESCANEO (decisión documentada): en spec 001 no existe aún ningún código de
/// Ticketing en Domain/Application (decisión P1: sin entidades de negocio), de modo que la
/// verificación sobre el árbol real pasa vacuo HOY. El guard anti-verde-vacuo no exige que
/// existan ficheros (no puede, sería falso); exige que la REGLA DETECTE: las teorías de muestras
/// comparten el mismo analizador que la verificación real, así que un regex roto rompe la suite
/// aunque el árbol siga vacío (criterio idéntico al de <c>LayerPurityTests</c>, tarea 3.1). Cuando
/// spec 003/004 cree los directorios <c>Ticketing/</c>, la regla de proyecto se activa sola.
/// </remarks>
public sealed class TicketingBillingBoundaryTests
{
    [Fact]
    public void Ticketing_NoBillingReference()
    {
        var backendRoot = LayerPurityScanner.FindBackendRoot();
        var ticketingSources = TicketingBillingBoundaryScanner.CollectTicketingSources(backendRoot);

        var violations = ticketingSources
            .SelectMany(source => TicketingBillingBoundaryScanner.Analyze(source.Path, source.Content))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"Ticketing referencia Billing más allá de IQuotaGuard:{Environment.NewLine}" +
            string.Join(Environment.NewLine, violations.Select(violation =>
                $"  billing en {violation.FilePath}:{violation.LineNumber} → «{violation.MatchedText}»")));

        // Verde vacuo HOY (P1): no hay ficheros de Ticketing que escanear (ticketingSources puede
        // ser 0). La fuerza del guard está arriba, en las teorías: usan el MISMO analizador, así
        // que una regla rota rompe la suite aunque el árbol siga vacío. Cuando spec 003/004 cree
        // Ticketing/, la verificación de proyecto se activa sola sin tocar este test.
        Assert.True(
            File.Exists(Path.Combine(backendRoot, "Fixedfy.sln")),
            "El escaneo necesita el árbol de código del monorepo presente (misma condición que LayerPurityTests).");
    }

    [Theory]
    [InlineData("using Fixedfy.Infrastructure.Billing;")]
    [InlineData("private readonly IBillingProvider _billing;")]
    [InlineData("return new MockBillingProvider(options, clock);")]
    [InlineData("services.AddSingleton<IBillingPlanReader, NoOpBillingPlanReader>();")]
    [InlineData("var spend = billingClient.Charge(tenant, plan);")]
    public void TicketingBillingScanner_SampleViolation_AreDetected(string sampleCode)
    {
        var violations = TicketingBillingBoundaryScanner.Analyze("CreateIncident.cs", sampleCode);

        Assert.NotEmpty(violations);
    }

    [Theory]
    [InlineData("using Fixedfy.Application.Ports;")]
    [InlineData("private readonly IQuotaGuard _quotaGuard;")]
    [InlineData("if (!_quotaGuard.AllowCreateTicket(tenant)) throw new QuotaExceededException(tenant, \"tickets\");")]
    [InlineData("await mediator.Publish(new QuotaExceeded(tenant, \"MaxTicketsPerMonth\", at));")]
    [InlineData("// Billing es otro contexto: esta mención es solo comentario, no referencia.")]
    [InlineData("/* using Fixedfy.Infrastructure.Billing; tampoco esto es referencia. */")]
    public void TicketingBillingScanner_AllowedSamples_NoViolation(string sampleCode)
    {
        var violations = TicketingBillingBoundaryScanner.Analyze("ResolveIncident.cs", sampleCode);

        Assert.Empty(violations);
    }

    [Fact]
    public void TicketingBillingScanner_RecognizesTicketingCode_ByPathAndNamespace()
    {
        var separator = Path.DirectorySeparatorChar;
        var byPath = new TicketingBillingBoundaryScanner.SourceFile(
            $"src{separator}Fixedfy.Domain{separator}Ticketing{separator}Incidents{separator}CreateIncident.cs",
            "namespace Fixedfy.Domain.Ticketing.Incidents;");
        var byNamespaceOnly = new TicketingBillingBoundaryScanner.SourceFile(
            $"src{separator}Fixedfy.Application{separator}UseCases{separator}SearchTickets.cs",
            "namespace Fixedfy.Application.Ticketing.Queries;");
        var foreign = new TicketingBillingBoundaryScanner.SourceFile(
            $"src{separator}Fixedfy.Domain{separator}Common{separator}ValueObject.cs",
            "namespace Fixedfy.Domain.Common;");

        Assert.True(TicketingBillingBoundaryScanner.IsTicketingCode(byPath));
        Assert.True(TicketingBillingBoundaryScanner.IsTicketingCode(byNamespaceOnly));
        Assert.False(TicketingBillingBoundaryScanner.IsTicketingCode(foreign));
    }
}
