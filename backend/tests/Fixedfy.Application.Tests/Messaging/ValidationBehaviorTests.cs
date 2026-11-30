using FluentValidation; // extension AddValidatorsFromAssembly (namespace FluentValidation)
using Fixedfy.Application.Messaging;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fixedfy.Application.Tests.Messaging;

/// <summary>
/// Tarea 4.3 (rojo) — plan §2/§10 y tasks 4.3: el <c>ValidationBehavior</c> propio del pipeline
/// MediatR ejecuta los <c>IValidator&lt;TRequest&gt;</c> de FluentValidation ANTES del handler,
/// para Commands y Queries. Un fallo de validación ABORTA el handler (nunca corre) y produce
/// <see cref="ValidationFailedException"/> (mapeada a 400 RFC7807 en Api — ver Api.Tests).
/// La validación de forma no sustituye autenticación/autorización (AGENTS §13).
/// </summary>
public sealed class ValidationBehaviorTests
{
    [Fact]
    public async Task ValidationBehavior_CommandWithValidationErrors_HandlerNeverRuns()
    {
        var (sender, recorder) = BuildMediator();

        var failure = await Record.ExceptionAsync(() => sender.Send(new CreateProbeCommand("no-es-un-email")));

        var validationFailure = Assert.IsType<ValidationFailedException>(failure);
        Assert.False(recorder.CommandRan);

        // Estructura propia del contrato API (code/errors), no ValidationException de FluentValidation.
        Assert.Equal("ValidationFailed", validationFailure.Code);
        Assert.Contains(validationFailure.Errors, error => error.Field == nameof(CreateProbeCommand.Email));
    }

    [Fact]
    public async Task ValidationBehavior_QueryWithValidationErrors_HandlerNeverRuns()
    {
        var (sender, recorder) = BuildMediator();

        var failure = await Record.ExceptionAsync(() => sender.Send(new GetProbeQuery("")));

        var validationFailure = Assert.IsType<ValidationFailedException>(failure);
        Assert.False(recorder.QueryRan);
        Assert.Equal("ValidationFailed", validationFailure.Code);
        Assert.Contains(validationFailure.Errors, error => error.Field == nameof(GetProbeQuery.Email));
    }

    [Fact]
    public async Task ValidationBehavior_ValidRequest_HandlerRuns()
    {
        var (sender, recorder) = BuildMediator();

        var result = await sender.Send(new CreateProbeCommand("dev@fixedfy.test"));

        Assert.Equal("command-ok", result);
        Assert.True(recorder.CommandRan);
    }

    /// <summary>Sin validator registrado para el request, el pipeline pasa directo (no rompe).</summary>
    [Fact]
    public async Task ValidationBehavior_NoValidatorRegistered_HandlerRuns()
    {
        var (sender, recorder) = BuildMediator();

        var result = await sender.Send(new UnvalidatedProbeQuery(42));

        Assert.Equal("query-42", result);
        Assert.True(recorder.UnvalidatedQueryRan);
    }

    /// <summary>
    /// Contrato anti-PII del log: el <c>Message</c> de la excepción (lo único que el
    /// <c>ExceptionHandlerMiddleware</c> de .NET 8 puede volcar a log con el stack) es genérico y
    /// NO contiene el valor del campo. Los detalles por campo viajan SOLO en <c>Errors</c>
    /// (respuesta al propio cliente).
    /// </summary>
    [Fact]
    public async Task ValidationBehavior_FailureMessage_ContainsNoFieldValues()
    {
        var (sender, _) = BuildMediator();
        const string sensitiveInput = "no-es-email-PII-secreta";

        var failure = await Record.ExceptionAsync(() => sender.Send(new CreateProbeCommand(sensitiveInput)));

        var validationFailure = Assert.IsType<ValidationFailedException>(failure);

        // Mensaje genérico apto para log: sin el valor sensible del input.
        Assert.DoesNotContain(sensitiveInput, validationFailure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("ValidationFailed", validationFailure.Code);

        // El error sí identifica el campo (nombre, no valor) para el cliente.
        Assert.Contains(validationFailure.Errors, error => error.Field == nameof(CreateProbeCommand.Email));
    }

    private static (IMediator Mediator, ExecutionRecorder Recorder) BuildMediator()
    {
        var recorder = new ExecutionRecorder();
        var services = new ServiceCollection();

        services.AddSingleton(recorder);
        // Abierto genérico mínimo: el behavior inyecta ILogger sin arrastrar el stack de logging
        // completo en el test unitario (en el host Web lo provee el propio builder).
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        services.AddValidatorsFromAssembly(typeof(ValidationBehaviorTests).Assembly, ServiceLifetime.Singleton);
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(typeof(ValidationBehaviorTests).Assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });

        return (services.BuildServiceProvider().GetRequiredService<IMediator>(), recorder);
    }
}

/// <summary>Registra si cada handler llegó a ejecutar (la aserción central de 4.3).</summary>
public sealed class ExecutionRecorder
{
    public bool CommandRan { get; set; }

    public bool QueryRan { get; set; }

    public bool UnvalidatedQueryRan { get; set; }
}

public sealed record CreateProbeCommand(string Email) : ICommand<string>;

public sealed record GetProbeQuery(string Email) : IQuery<string>;

public sealed record UnvalidatedProbeQuery(int Id) : IQuery<string>;

public sealed class CreateProbeCommandValidator : AbstractValidator<CreateProbeCommand>
{
    public CreateProbeCommandValidator()
    {
        RuleFor(command => command.Email).NotEmpty().EmailAddress();
    }
}

public sealed class GetProbeQueryValidator : AbstractValidator<GetProbeQuery>
{
    public GetProbeQueryValidator()
    {
        RuleFor(query => query.Email).NotEmpty().EmailAddress();
    }
}

public sealed class CreateProbeCommandHandler(ExecutionRecorder recorder) : IRequestHandler<CreateProbeCommand, string>
{
    public Task<string> Handle(CreateProbeCommand request, CancellationToken cancellationToken)
    {
        recorder.CommandRan = true;
        return Task.FromResult("command-ok");
    }
}

public sealed class GetProbeQueryHandler(ExecutionRecorder recorder) : IRequestHandler<GetProbeQuery, string>
{
    public Task<string> Handle(GetProbeQuery request, CancellationToken cancellationToken)
    {
        recorder.QueryRan = true;
        return Task.FromResult("query-ok");
    }
}

public sealed class UnvalidatedProbeQueryHandler(ExecutionRecorder recorder) : IRequestHandler<UnvalidatedProbeQuery, string>
{
    public Task<string> Handle(UnvalidatedProbeQuery request, CancellationToken cancellationToken)
    {
        recorder.UnvalidatedQueryRan = true;
        return Task.FromResult($"query-{request.Id}");
    }
}
