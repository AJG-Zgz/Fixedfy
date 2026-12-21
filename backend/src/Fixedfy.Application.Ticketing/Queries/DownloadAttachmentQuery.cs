using Fixedfy.Application.Messaging;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentValidation;
using MediatR;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Descarga de un adjunto por su clave opaca de storage (spec 008, US-2/D5): <c>GET
/// /api/v1/attachments/{key}</c>. La query localiza el adjunto TENANT-SCOPED y autoriza al
/// caller con <c>Incident:View</c> (por BD por petición) sobre la incidencia PROPIETARIA; el
/// RESULTADO son los METADATOS (<see cref="AttachmentDownload"/>): el STREAM lo abre la Api
/// (T4) con <c>IFileStorage.OpenReadAsync(key)</c> y le aplica las cabeceras seguras de D5
/// (<c>Content-Disposition: attachment</c>, <c>X-Content-Type-Options: nosniff</c>,
/// <c>Content-Security-Policy: sandbox</c>; inline solo imágenes). Reparto documentado: la capa
/// de casos de uso jamás transporta el contenido — los metadatos solo se entregan tras lookup
/// tenant-scoped + permiso, de modo que la Api jamás recibe una clave no autorizada.
/// </summary>
/// <remarks>
/// <para>
/// <b>404 uniforme (sin oráculo, US-2)</b>: clave inexistente, de OTRO tenant, malformada o
/// caller sin <c>Incident:View</c> devuelven el MISMO <see cref="IncidentErrors.NotFound"/>.
/// La forma de la clave se valida con el VO <see cref="StorageKey"/> ANTES del lookup (una
/// clave malformada jamás existió: 404 sin tocar el lector; defensa contra path traversal en
/// la ruta de descarga — imposible por construcción, D4, pero verificada).
/// </para>
/// <para>
/// <b>Sin auditoría</b>: lectura (§10 — mantener consistencia con 005/007). El
/// <paramref name="ActorId"/> lo resuelve la Api desde el token; el tenant, SIEMPRE del
/// contexto autenticado (jamás de la petición, AGENTS §15).
/// </para>
/// </remarks>
public sealed record DownloadAttachmentQuery(Guid ActorId, string StorageKey) : IQuery<Result<AttachmentDownload>>;

public sealed class DownloadAttachmentQueryValidator : AbstractValidator<DownloadAttachmentQuery>
{
    public DownloadAttachmentQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();

        // Forma de la clave (replica el VO StorageKey para el 404 uniforme del endpoint): la
        // clave opaca es 1..128 sin parámetros; malformada ⇒ "no existe" (sin oráculo).
        RuleFor(x => x.StorageKey).NotEmpty();
        RuleFor(x => x.StorageKey)
            .Must(key => key is null || key.Trim().Length <= StorageKey.MaxLength)
            .WithMessage($"Storage key cannot exceed {StorageKey.MaxLength} characters");
    }
}

public sealed class DownloadAttachmentQueryHandler(
    IAttachmentReader attachments,
    ITenantPermissionReader permissions,
    ITenantContext tenantContext) : IRequestHandler<DownloadAttachmentQuery, Result<AttachmentDownload>>
{
    public async Task<Result<AttachmentDownload>> Handle(DownloadAttachmentQuery request, CancellationToken cancellationToken)
    {
        // El tenant SIEMPRE del contexto autenticado (jamás de la petición, AGENTS §15).
        if (tenantContext.TenantId is not Guid tenantId)
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NoTenantContext);
        }

        // Forma de la clave ANTES del lookup: una clave malformada jamás existió → el MISMO 404
        // (sin oráculo, sin tocar el lector; imposible por construcción, D4, pero verificada).
        var storageKey = StorageKey.Create(request.StorageKey);
        if (storageKey.IsFailure)
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NotFound);
        }

        // Lookup TENANT-SCOPED: null ⇔ inexistente O de otro tenant (el puerto es ciego a
        // filas cross-tenant — 404 uniforme, sin oráculo, US-2/D5).
        var attachment = await attachments.FindAsync(tenantId, request.StorageKey, cancellationToken);
        if (attachment is null)
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NotFound);
        }

        // Permiso Incident:View del caller sobre la incidencia PROPIETARIA (D5, por BD por
        // petición). Sin permiso → el MISMO 404 (inexistente ≡ ajeno ≡ sin permiso — sin
        // oráculo de existencia ni de permiso).
        if (!await permissions.HasPermissionAsync(
                request.ActorId, tenantId, IncidentPermissions.View, cancellationToken))
        {
            return Result.Failure<AttachmentDownload>(IncidentErrors.NotFound);
        }

        return Result.Success(attachment);
    }
}
