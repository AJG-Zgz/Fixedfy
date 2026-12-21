namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Lectura de PERMISOS del actor por petición (spec 007 US-2/US-3, D9; autorización por
/// permisos de 003, AGENTS §3). Puerto PROPIO del contexto Ticketing (no referencia a Identity):
/// Infrastructure (T3) lo implementa delegando en el resolver de permisos de 003
/// (<c>IMembershipPermissionsResolver</c> → <c>PermissionPolicy</c>), que resuelve contra BD por
/// petición (nunca desde claims del token — revocación inmediata).
/// </summary>
/// <remarks>
/// <para>
/// La Api aplica las políticas de permiso como PRIMERA barrera (gates de 003/004); Application
/// aplica ESTA segunda barrera en Commands Y Queries (defensa en profundidad, AGENTS §14/§15 —
/// FluentValidation no es autorización):
/// <list type="bullet">
/// <item><see cref="Commands.AssignIncidentCommandHandler"/> exige
/// <see cref="IncidentPermissions.Assign"/> → sin él, 403 <c>Incident.AssignForbidden</c>.</item>
/// <item><see cref="Commands.AddIncidentCommentCommandHandler"/> exige
/// <see cref="IncidentPermissions.CommentInternal"/> cuando <c>is-internal</c> → sin él, 403
/// <c>Incident.InternalCommentForbidden</c> (D9: semántica de permiso, no de forma).</item>
/// <item><see cref="Queries.GetIncidentQueryHandler"/> usa
/// <see cref="IncidentPermissions.CommentInternal"/> para decidir el filtrado de comentarios
/// internos y del timeline (D9 en lectura, sin oráculo).</item>
/// </list>
/// </para>
/// <para>
/// Un permiso desconocido o un actor sin membership activa ⇒ <see langword="false"/>
/// (fail-closed, semántica de <c>PermissionPolicy</c> de 003).
/// </para>
/// </remarks>
public interface ITenantPermissionReader
{
    /// <summary>
    /// ¿Tiene el usuario el permiso indicado en el tenant (membership activa + rol que lo otorga)?
    /// Solo lectura; por petición, sin caché.
    /// </summary>
    Task<bool> HasPermissionAsync(Guid userId, Guid organizationId, string permission, CancellationToken cancellationToken = default);
}

/// <summary>
/// Nombres canónicos de los permisos Incident:* del catálogo de 003 que consume Ticketing.
/// Constantes duplicadas AQUÍ (el contexto Ticketing no referencia a Identity, AGENTS §3); los
/// valores DEBEN coincidir con el catálogo <c>Permissions</c> de 003 — la implementación de
/// Infrastructure resuelve contra ese catálogo y T4 registra las políticas con los mismos
/// strings; cualquier drift se detecta en los tests de 003/007.
/// </summary>
public static class IncidentPermissions
{
    public const string Assign = "Incident:Assign";
    public const string Transition = "Incident:Transition";
    public const string Comment = "Incident:Comment";
    public const string CommentInternal = "Incident:CommentInternal";
    public const string View = "Incident:View";
}
