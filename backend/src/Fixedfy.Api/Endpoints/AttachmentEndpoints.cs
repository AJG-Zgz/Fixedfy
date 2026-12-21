using System.Globalization;
using System.Text;
using Fixedfy.Api.Setup;
using Fixedfy.Application.Identity;
using Fixedfy.Application.Storage;
using Fixedfy.Application.Ticketing;
using Fixedfy.Application.Ticketing.Queries;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints de ADJUNTOS — TICKETING (spec 008, US-2/D5 + ENMIENDA 1 RATIFICADA):
/// <c>GET /api/v1/incidents/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c>. Api solo
/// traduce HTTP ↔ queries y compone la respuesta binaria: la AUTORIZACIÓN real es el permiso
/// <c>Incident:View</c> que la query resuelve por BD por petición sobre el incidente propietario
/// (la política de Api es la de MEMBER autenticado — <see cref="AuthorizationSetup.AuthenticatedPolicy"/> —
/// porque el contrato US-2 manda 404 UNIFORME también para «sin permiso»; un 403 de política
/// sería un oráculo de existencia ajena ante un member sin el permiso). El aislamiento vive en
/// repos+convención (inexistente ≡ cross-tenant ≡ attachmentId ajeno → el MISMO 404
/// <c>IncidentNotFound</c>, sin oráculo) y las cabeceras seguras de D5 (nosniff / CSP sandbox /
/// Content-Disposition construida a mano) viven aquí.
/// </summary>
/// <remarks>
/// <para>
/// <b>Enmienda 1 (el <c>storageKey</c> JAMÁS sale del backend)</b>: la ruta de descarga es la
/// SUB-recurso de la incidencia, no una ruta global por clave. El lookup es incidente → hijas
/// por <c>attachmentId</c>; la clave opaca del proveedor llega en el resultado de la query SOLO
/// como dato interno de Api para <c>IFileStorage.OpenReadAsync</c> y JAMÁS se serializa (el
/// cliente solo conoce <c>attachmentId</c>, que recibe en el 201 y en el detalle).
/// </para>
/// <para>
/// El <c>Content-Type</c> de la respuesta es el CANÓNICO de la allowlist D3 (confirmado por
/// magic bytes en la subida, no el declarado por el cliente). El <c>filename</c> de
/// <c>Content-Disposition</c> es SIEMPRE el SANEADO persistido en la subida (D8 — el original
/// del part se descarta y jamás se reconstruye). La ausencia del objeto en el storage
/// (carrera tras el lookup de metadatos) es el mismo 404 uniforme, sin filtrar el fallo.
/// </para>
/// </remarks>
public static class AttachmentEndpoints
{
    /// <summary>Imágenes de la allowlist D3 servidas inline (el resto: <c>attachment</c>).</summary>
    private static readonly HashSet<string> InlineContentTypes = new(StringComparer.Ordinal)
    {
        "image/png",
        "image/jpeg",
        "image/gif",
        "image/webp",
    };

    /// <summary>Monta la ruta de descarga de adjuntos sobre <c>/api/v1/incidents</c>.</summary>
    public static WebApplication MapAttachmentEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var incidents = app.MapGroup($"/{ApiVersions.V1RoutePrefix}/incidents")
            .WithTags("Ticketing");

        // US-2 (008, Enmienda 1): descarga por attachmentId del incidente propietario. Policy de
        // member autenticado (gate de sesión + gates heredados 003/004); el 404-sin-permiso lo
        // da la query (Incident:View por BD por petición) para NO crear oráculo de existencia.
        incidents.MapGet("/{id:guid}/attachments/{attachmentId:guid}", DownloadAsync)
            .RequireAuthorization(AuthorizationSetup.AuthenticatedPolicy)
            .WithName("downloadAttachment")
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> DownloadAsync(
        Guid id,
        Guid attachmentId,
        HttpContext httpContext,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (!IncidentEndpoints.TryGetActor(httpContext.User, out var actorId))
        {
            await TenancyProblemWriter.WriteAsync(httpContext, AuthErrors.NoActiveMembership);
            return Results.Empty;
        }

        // Metadatos SOLO tras lookup tenant-scoped + permiso Incident:View (inexistente ≡
        // cross-tenant ≡ attachmentId ajeno a la incidencia ≡ sin permiso → el MISMO 404).
        var result = await sender.Send(new DownloadAttachmentQuery(actorId, id, attachmentId), cancellationToken);
        if (result.IsFailure)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, result.Error);
            return Results.Empty;
        }

        var download = result.Value;

        // La clave opaca (dato interno del record de Application, NUNCA serializado) resuelve el
        // stream aquí; una carrera con el storage (objeto ya ausente) es el mismo 404 uniforme.
        var storage = httpContext.RequestServices.GetRequiredService<IFileStorage>();
        var stream = await storage.OpenReadAsync(download.StorageKey, cancellationToken);
        if (stream is null)
        {
            await TenancyProblemWriter.WriteAsync(httpContext, IncidentErrors.NotFound);
            return Results.Empty;
        }

        // Cabeceras seguras D5 (§5): nosniff + CSP sandbox; inline SOLO imágenes de la allowlist
        // (HashSet exacto), resto attachment. Content-Disposition construida a mano (helper:
        // " y \ escapados, no-ASCII → _ + filename* RFC 5987; filename SIEMPRE el saneado de
        // los metadatos) — Results.File(stream, contentType) NO pisa Content-Disposition.
        var inline = InlineContentTypes.Contains(download.ContentType);
        httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
        httpContext.Response.Headers["Content-Security-Policy"] = "sandbox";
        httpContext.Response.Headers.ContentDisposition = BuildContentDisposition(inline, download.FileName);

        return Results.File(stream, download.ContentType);
    }

    /// <summary>
    /// Cabecera <c>Content-Disposition</c> sin inyección de cabeceras: el parámetro plano
    /// <c>filename</c> se compone en ASCII seguro (no-ASCII → <c>_</c>; <c>"</c> y <c>\</c>
    /// sustituidos por <c>_</c>, sin barra invertida) y el nombre REAL viaja en
    /// <c>filename*=UTF-8''…</c> con codificación RFC 5987 (solo los atributos
    /// <c>ALPHA/DIGIT/-._~</c> sin escape; el resto, bytes UTF-8 percent-encoded).
    /// </summary>
    internal static string BuildContentDisposition(bool inline, string fileName)
    {
        var type = inline ? "inline" : "attachment";

        var ascii = new StringBuilder(fileName.Length);
        foreach (var character in fileName)
        {
            if (character is >= (char)0x20 and <= (char)0x7E and not '\\' and not '"')
            {
                ascii.Append(character);
            }
            else
            {
                ascii.Append('_');
            }
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{type}; filename=\"{ascii}\"; filename*=UTF-8''{EncodeRfc5987(fileName)}");
    }

    /// <summary>Serialización RFC 5987 (p. ej. nombre con acentos o espacios) del filename.</summary>
    private static string EncodeRfc5987(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var builder = new StringBuilder(bytes.Length);
        foreach (var byteValue in bytes)
        {
            var character = (char)byteValue;
            if (character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '.' or '_' or '~')
            {
                builder.Append(character);
            }
            else
            {
                builder.Append('%').Append(byteValue.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }
}
