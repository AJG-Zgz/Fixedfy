using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lector EF de METADATOS de adjuntos por clave de storage (spec 008, D5 + ENMIENDA 1;
/// implementa el puerto exacto <see cref="IAttachmentReader"/>): lookup TENANT-SCOPED por
/// <c>UX_Attachments_OrganizationId_StorageKey</c>. Tras la Enmienda 1 el flujo vivo de descarga
/// (<c>GET /api/v1/incidents/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c>) usa
/// <c>IIncidentRepository.GetAsync</c>; este lector queda como lectura ALTERNATIVA por clave
/// (contrato y tests de doble barrera conservados). El contenido JAMÁS pasa por aquí: la Api
/// (T4) abre el stream con <c>IFileStorage.OpenReadAsync</c> — este lector solo devuelve los
/// metadatos (con la clave como dato interno de Api, jamás serializada).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento (AGENTS §3/§15)</b>: el filtro global de <c>Attachment</c> (propiedad shadow
/// de tenant, declarado en <see cref="FixedfyDbContext.OnModelCreating"/>) es la PRIMERA
/// barrera y el parámetro <paramref name="organizationId"/> la segunda; sin
/// <c>IgnoreQueryFilters</c>. Una clave de OTRO tenant es indistinguible de una inexistente
/// (ambas <see langword="null"/> — 404 uniforme sin oráculo, US-2/D5). El parámetro NO es
/// fuente de autoridad: Application lo recibe del <c>ITenantContext</c> derivado del JWT.
/// </para>
/// <para>
/// <b>La consulta usa el índice único-tenant</b> <c>UX_Attachments_OrganizationId_StorageKey</c>
/// (<see cref="AttachmentConfiguration"/>): el par <c>(OrganizationId, StorageKey)</c> resuelve
/// el adjunto en una sola lectura por índice. La clave llega como <see langword="string"/> del
/// puerto (Application la valida ANTES con el VO; una forma inválida jamás alcanza aquí — y si
/// alcanzara, el filtro/la igualdad de textura del motor la deja en cero filas: sin columnas
/// afectadas, sin excepción).
/// </para>
/// <para>
/// <b>Sin tracking</b>: la lectura es proyección pura (metadatos a <see cref="AttachmentDownload"/>);
/// ninguna mutación pasa por este lector (el agregado solo muta vía <c>IIncidentRepository</c>).
/// </para>
/// </remarks>
public sealed class EfAttachmentReader(FixedfyDbContext dbContext) : IAttachmentReader
{
    public async Task<AttachmentDownload?> FindAsync(
        Guid organizationId,
        string storageKey,
        CancellationToken cancellationToken = default)
    {
        var download = await dbContext.Attachments
            .Where(attachment =>
                EF.Property<Guid>(attachment, AttachmentConfiguration.OrganizationIdShadowName) == organizationId
                && (string)attachment.StorageKey == storageKey)
            .Select(attachment => new AttachmentDownload(
                attachment.Id.Value,
                EF.Property<Guid>(attachment, AttachmentConfiguration.IncidentIdShadowName),
                attachment.FileName.Value,
                attachment.ContentType.Value,
                attachment.SizeBytes,
                attachment.StorageKey.Value))
            .FirstOrDefaultAsync(cancellationToken);

        return download;
    }
}
