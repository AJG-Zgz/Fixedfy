using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging;

namespace Fixedfy.Api.Setup;

/// <summary>
/// <c>ForwardedHeaders</c> con confianza EXPLÍCITA (remediación BE-05, auditoría 10.2). Antes:
/// activar el flag de plataforma vaciaba <c>KnownProxies/KnownNetworks</c> —paridad con el
/// auto-register del framework, sí, pero con el flag llegado por cualquier fuente de
/// configuración eso significaba "confiar en quien sea": un cliente forjaba
/// <c>X-Forwarded-Proto: https</c> y activaba el gate HSTS (y, en specs futuras, el scheme de
/// cookies y el IP de rate-limit).
/// </summary>
/// <remarks>
/// Política elegida (mínima honesta, sin inventar abstracciones):
/// <list type="bullet">
/// <item>Flag <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> ausente o false ⇒ sin middleware (el
/// TLS de deploy/Dockerfile.api es directo en 8443: no hacen falta cabeceras).</item>
/// <item>Flag ON con <c>Security:Forwarded:KnownProxies</c> y/o <c>Security:Forwarded:KnownNetworks</c>
/// (CIDR; <see cref="IPNetwork"/> de .NET 8 parsea <c>dirección/tamaño</c> nativamente, así que no
/// hay que inventar pares base/máscara) ⇒ confianza SOLO en esas entradas: se parte de listas
/// vacías y se rellenan con lo explícito; el middleware aplica <c>XForwardedFor|XForwardedProto</c>.</item>
/// <item>Flag ON sin ninguna lista ⇒ NO se aplica la reescritura y se registra WARNING accionable
/// (fail-closed). "Confiar en el proxy inmediato" requiere saber cuál es; sin datos de red no es
/// posible, así que la alternativa segura era rechazar — no la paridad con el defaults del
/// framework, que era exactamente el vector hallado.</item>
/// <item>Entrada no parseable ⇒ <see cref="InvalidOperationException"/> en el arranque (config
/// mala se grita, no se ignora en silencio).</item>
/// </list>
/// El bloque vivía inline en Program.cs; se extrae aquí para poder testear las decision-table sin
/// host (<c>BuildOptions</c>) y dejar el pipeline legible.
/// </remarks>
public static class ForwardedHeadersSetup
{
    /// <summary>Mismo flag de plataforma que entiende el host (leído aquí post-Build, ver Program).</summary>
    public const string EnabledKey = "ASPNETCORE_FORWARDEDHEADERS_ENABLED";

    /// <summary>Sección de IPs del proxy inmediato (una por índice).</summary>
    public const string KnownProxiesKey = "Security:Forwarded:KnownProxies";

    /// <summary>Sección de redes en notación CIDR (p. ej. <c>10.0.0.0/8</c>), una por índice.</summary>
    public const string KnownNetworksKey = "Security:Forwarded:KnownNetworks";

    /// <summary>
    /// Registra <c>UseForwardedHeaders</c> según la política de <see cref="ForwardedHeadersSetup"/>.
    /// Debe ir ANTES de los componentes que leen el scheme (gate HSTS de 9.4) y del guard de tenant.
    /// </summary>
    public static WebApplication UseFixedfyForwardedHeaders(this WebApplication app, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        var options = BuildOptions(app.Configuration, logger ?? app.Logger);
        if (options is not null)
        {
            app.UseForwardedHeaders(options);
        }

        return app;
    }

    /// <summary>
    /// Tabla de decisión pura (internal para tests unitarios): devuelve las opciones listas para
    /// confiar SOLO en las entradas configuradas, o <see langword="null"/> (no aplicar).
    /// </summary>
    internal static ForwardedHeadersOptions? BuildOptions(IConfiguration configuration, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var flag = configuration[EnabledKey];
        if (!string.Equals(flag?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var configuredProxies = ReadList(configuration, KnownProxiesKey);
        var configuredNetworks = ReadList(configuration, KnownNetworksKey);

        if (configuredProxies.Length == 0 && configuredNetworks.Length == 0)
        {
            // BE-05 fail-closed: sin lista de confianza explícita no se reescribe nada.
            logger?.LogWarning(
                "Forwarded headers habilitados ({FlagKey}) sin lista de confianza: configure " +
                "'{ProxiesKey}' (IPs) y/o '{NetworksKey}' (CIDR) con el proxy inmediato. " +
                "La reescritura X-Forwarded-* NO se aplica (fail-closed).",
                EnabledKey,
                KnownProxiesKey,
                KnownNetworksKey);
            return null;
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };

        // Partir de listas vacías = la única fuente de verdad es la config (los defaults de la
        // plataforma añadirían confianza silenciosa en loopback).
        options.KnownProxies.Clear();
        options.KnownNetworks.Clear();

        foreach (var raw in configuredProxies)
        {
            if (!IPAddress.TryParse(raw, out var proxy))
            {
                throw new InvalidOperationException(
                    $"'{KnownProxiesKey}' contiene una dirección IP no válida: '{raw}'.");
            }

            // .NET 8: KnownProxies es IList<IPAddress> (el puerto del proxy no es identificativo).
            options.KnownProxies.Add(proxy);
        }

        foreach (var raw in configuredNetworks)
        {
            // Doble IPNetwork en .NET 8 (HttpOverrides vs System.Net): KnownNetworks usa el del
            // paquete de middleware. Se parsea CIDR explícitamente "dirección/tamaño" con validación
            // por familia (v4 ≤32, v6 ≤128) — el ctor de HttpOverrides no acota v4 y fallar lejos
            // (config callada) no es opción.
            if (!TryParseCidr(raw, out var baseAddress, out var prefixLength))
            {
                throw new InvalidOperationException(
                    $"'{KnownNetworksKey}' contiene una red CIDR no válida: '{raw}' (formato: dirección/tamaño, ej. 10.0.0.0/8).");
            }

            options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(baseAddress, prefixLength));
        }

        return options;
    }

    private static bool TryParseCidr(string value, out IPAddress baseAddress, out int prefixLength)
    {
        baseAddress = IPAddress.Any;
        prefixLength = 0;

        var parts = value.Split('/');
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0].Trim(), out var parsed)
            || !int.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var prefix))
        {
            return false;
        }

        var maxPrefix = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        if (prefix < 0 || prefix > maxPrefix)
        {
            return false;
        }

        baseAddress = parsed;
        prefixLength = prefix;
        return true;
    }

    private static string[] ReadList(IConfiguration configuration, string sectionKey)
        => configuration
            .GetSection(sectionKey)
            .GetChildren()
            .Select(section => section.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .ToArray();
}
