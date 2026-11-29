using Fixedfy.Api.Resources;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Options;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Localización de las respuestas de la API (spec 001 §7, tarea 2.7). Exactamente dos culturas —
/// <c>es-ES</c> y <c>en</c>— con español por defecto, igual que web y móvil.
/// </summary>
/// <remarks>
/// <para>
/// El origen de la cultura es solo <c>Accept-Language</c>: se retiran los proveedores de cookie y de
/// query string porque una API REST no tiene sesión de navegador ni debe permitir que un
/// <c>?culture=</c> cambie el contrato de error. La cultura nunca se toma del cuerpo ni de un valor
/// de configuración del cliente (AGENTS.md §15: el cliente no es autoridad).
/// </para>
/// <para>
/// Debe aplicarse ANTES de <c>UseExceptionHandler</c> y <c>UseStatusCodePages</c> para que
/// <see cref="IRequestCultureFeature"/> esté resuelto cuando <see cref="ProblemDetailsSetup"/> arma
/// el cuerpo RFC 7807.
/// </para>
/// </remarks>
public static class LocalizationSetup
{
    /// <summary>Registra las opciones de localización de Fixedfy (dos culturas, defecto español).</summary>
    public static IServiceCollection AddFixedfyLocalization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Configure<RequestLocalizationOptions>(options =>
        {
            // SupportedCultures se declara con las mismas dos culturas: el formateo de fechas e
            // importes de cualquier respuesta futura tampoco puede apoyarse en una tercera.
            options.SupportedCultures = ProblemDetailsTexts.SupportedUICultures;
            options.SupportedUICultures = ProblemDetailsTexts.SupportedUICultures;
            options.DefaultRequestCulture = new RequestCulture(ProblemDetailsTexts.DefaultUICulture);
            options.RequestCultureProviders =
            [
                new AcceptLanguageHeaderRequestCultureProvider(),
            ];
        });

        return services;
    }

    /// <summary>
    /// Aplica el middleware de localización. Llamar siempre, antes de la convención de errores.
    /// </summary>
    public static WebApplication UseFixedfyRequestLocalization(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var options = app.Services.GetRequiredService<IOptions<RequestLocalizationOptions>>();
        app.UseRequestLocalization(options.Value);
        return app;
    }
}
