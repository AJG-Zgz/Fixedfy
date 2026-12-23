using Fixedfy.Application.Identity.Behaviors;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Messaging;
using FluentValidation; // ServiceCollectionExtensions.AddValidatorsFromAssemblies vive en este namespace
using Microsoft.Extensions.DependencyInjection;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Composition root del pipeline CQRS (tarea 4.4; plan §D1): MediatR + handlers + validators +
/// <see cref="ValidationBehavior{TRequest,TResponse}"/> global, cableados aquí y no en Application
/// porque SOLO Api conoce todos los ensamblados con casos de uso (spec 002+ sumarán los suyos
/// propios; el seam de pruebas vive en este ensamblado). Application define los contratos; el
/// registro vive donde nace el host (AGENTS §2).
/// </summary>
public static class MessagingSetup
{
    /// <summary>
    /// Registra mediación y validación para los ensamblados de Application (casos de uso reales,
    /// aún ninguno en spec 001) y del propio Api (handlers/validators del seam, inactivos sin la
    /// bandera de pruebas). Idempotente en el sentido de que se llama una única vez por host —
    /// registrar dos veces duplicaría handlers; el test de composición lo cubre sobre el host real.
    /// </summary>
    public static IServiceCollection AddFixedfyMessaging(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Ensamblados analizados: Application (puertos/marcadores), Application.Identity
        // (comandos/handlers/validadores de auth, spec 002), Application.Ticketing (comandos/
        // queries/handlers/validadores de taxonomía, spec 005 — spec 005 T4), Application.
        // Notification (queries/commands/consumidores de eventos de Ticketing, spec 009 T1 —
        // los 5 handlers de eventos se registran por scanning: un evento publicado tras commit
        // crea sus notificaciones in-app/email) + Api (seam gated).
        var assemblies = new[]
        {
            typeof(ICommand<>).Assembly,
            typeof(LoginCommand).Assembly,
            typeof(Fixedfy.Application.Ticketing.TaxonomyErrors).Assembly,
            typeof(Fixedfy.Application.Notification.NotificationErrors).Assembly,
            typeof(MessagingSetup).Assembly,
        };

        // AddValidatorsFromAssembly(s) (FluentValidation.DependencyInjectionExtensions, plan §9):
        // includeInternalTypes=true porque la convención del repo marca internal la superficie de
        // Api no contratada (validators del seam incluidos); sin la bandera, el escáner de FV solo
        // ve públicos y el pipeline quedaría silenciosamente sin validadores (refutado por el test
        // de composición: validators=0 → 400 imposible).
        services.AddValidatorsFromAssemblies(assemblies, includeInternalTypes: true);

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblies(assemblies);

            // Global y abierto: rige para TODO request futuro, Commands y Queries por igual
            // (AGENTS §13; sin él, un handler nuevo se quedaría sin validación silenciosamente).
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));

            // Auditoría de auth (spec 002, tarea 1.6): solo actúa sobre LoginCommand/RefreshCommand/
            // LogoutCommand; el resto de requests lo atraviesa sin registrar nada.
            cfg.AddOpenBehavior(typeof(AuditingBehavior<,>));

            // Auditoría de la taxonomía de Ticketing (spec 005, T2): acciones CategoryCreated/
            // Updated, PriorityCreated/Updated (+ variantes Failed) y TaxonomySeeded (semilla
            // perezosa D3, solo si ESTA petición sembró); el resto de requests sin entrada.
            cfg.AddOpenBehavior(typeof(Fixedfy.Application.Ticketing.Behaviors.TaxonomyAuditingBehavior<,>));

            // Auditoría de incidencias de Ticketing (spec 006, T2): acciones IncidentCreated/
            // IncidentCreateFailed con diff SIN descripción ni emails (ids); el behavior de
            // taxonomía queda INTACTO (otra familia de acciones, misma tabla).
            cfg.AddOpenBehavior(typeof(Fixedfy.Application.Ticketing.Behaviors.IncidentAuditingBehavior<,>));
        });

        return services;
    }
}
