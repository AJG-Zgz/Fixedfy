using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Domain.Common;
using Fixedfy.Infrastructure.Identity;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Tests.Identity;

/// <summary>
/// Runner PURO del job de retención (spec 004, H-10/H-14): NoOp con <c>Enabled=false</c> sin
/// tocar MediatR; tick enviado con Enabled=true; los FALLOS (excepción o error de dominio) no
/// rompen el runner (el siguiente ciclo reintenta, idempotente). El adaptador
/// <c>IHostedService</c> y su wiring en el host son de BE-04.
/// </summary>
public sealed class RetentionAnonymizationJobRunnerTests : IDisposable
{
    /// <summary>H-14: con retención deshabilitada el tick es NoOp observable — el comando NO se
    /// envía (sin leer candidatos, sin auditoría), solo queda el log del job.</summary>
    [Fact]
    public async Task ExecuteTick_Disabled_DoesNotSendCommand()
    {
        var sender = new RecordingSender();
        var runner = CreateRunner(sender, enabled: false, days: 90);

        var outcome = await runner.ExecuteTickAsync();

        Assert.False(outcome.Executed);
        Assert.True(outcome.Disabled);
        Assert.False(outcome.Failed);
        Assert.Equal(0, outcome.Examined);
        Assert.Empty(sender.SentCommands);
    }

    [Fact]
    public async Task ExecuteTick_Enabled_SendsCommandAndReturnsCounts()
    {
        var sender = new RecordingSender();
        sender.NextResult = Result<RetentionTickResult>.Success(new RetentionTickResult(3, 2, 1));
        var runner = CreateRunner(sender, enabled: true, days: 90);

        var outcome = await runner.ExecuteTickAsync();

        Assert.True(outcome.Executed);
        Assert.False(outcome.Disabled);
        Assert.False(outcome.Failed);
        Assert.Equal(3, outcome.Examined);
        Assert.Equal(2, outcome.Anonymized);
        Assert.Equal(1, outcome.Skipped);

        var command = Assert.Single(sender.SentCommands);
        Assert.IsType<RetentionAnonymizationTickCommand>(command);
    }

    /// <summary>H-10: una excepción del caso de uso NO rompe el runner ni el host — se
    /// registra y el siguiente ciclo reintenta (caso de uso idempotente).</summary>
    [Fact]
    public async Task ExecuteTick_SenderThrows_ReturnsFailedOutcomeWithoutThrowing()
    {
        var sender = new RecordingSender { NextException = new InvalidOperationException("BD caída") };
        var runner = CreateRunner(sender, enabled: true, days: 90);

        var outcome = await runner.ExecuteTickAsync();

        Assert.False(outcome.Executed);
        Assert.True(outcome.Failed);
        Assert.Equal(0, outcome.Examined);
    }

    /// <summary>Un error de DOMINIO del caso de uso (Result.IsFailure) tampoco rompe el
    /// runner: mismo contrato de reintento que la excepción.</summary>
    [Fact]
    public async Task ExecuteTick_DomainFailure_ReturnsFailedOutcomeWithoutThrowing()
    {
        var sender = new RecordingSender
        {
            NextResult = Result.Failure<RetentionTickResult>(new Error("Retention.StoreUnavailable", "Fallo simulado")),
        };
        var runner = CreateRunner(sender, enabled: true, days: 90);

        var outcome = await runner.ExecuteTickAsync();

        Assert.False(outcome.Executed);
        Assert.True(outcome.Failed);
    }

    /// <summary>El período del job es el fijado por el plan (D4: ~6 horas con PeriodicTimer).</summary>
    [Fact]
    public void DefaultPeriod_IsSixHours()
    {
        Assert.Equal(TimeSpan.FromHours(6), RetentionAnonymizationJobRunner.DefaultPeriod);
    }

    // ---------- helpers ----------

    private ServiceProvider? _provider;

    private RetentionAnonymizationJobRunner CreateRunner(
        RecordingSender sender,
        bool enabled,
        int days)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISender>(sender);
        // El provider NO se dispone aquí: el runner lo usa en el tick (scope factory).
        _provider = services.BuildServiceProvider();

        return new RetentionAnonymizationJobRunner(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new RetentionOptions { Enabled = enabled, Days = days }),
            NullLogger<RetentionAnonymizationJobRunner>.Instance);
    }

    public void Dispose() => _provider?.Dispose();

    /// <summary>Stub de <see cref="ISender"/> que graba los comandos enviados y programa el
    /// resultado (éxito, fallo de dominio o excepción) del siguiente envío.</summary>
    private sealed class RecordingSender : ISender
    {
        public List<object> SentCommands { get; } = [];

        public Result<RetentionTickResult>? NextResult { get; set; }

        public Exception? NextException { get; set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            SentCommands.Add(request);
            if (NextException is not null)
            {
                throw NextException;
            }

            if (NextResult is null)
            {
                throw new InvalidOperationException("Stub sin resultado programado.");
            }

            return Task.FromResult((TResponse)(object)NextResult);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest
        {
            SentCommands.Add(request!);
            if (NextException is not null)
            {
                throw NextException;
            }

            return Task.CompletedTask;
        }

        public Task<object?> Send(object request, CancellationToken cancellationToken = default)
        {
            SentCommands.Add(request);
            if (NextException is not null)
            {
                throw NextException;
            }

            return Task.FromResult<object?>(NextResult);
        }

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("El job de retención no usa streaming.");

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("El job de retención no usa streaming.");
    }
}
