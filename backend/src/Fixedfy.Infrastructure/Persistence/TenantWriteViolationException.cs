namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Escritura rechazada por el criterio estrella D4 (spec 016, hallazgo DB-002/BE-201): una
/// entidad <c>Added</c>/<c>Modified</c> con propiedad de tenant (<c>OrganizationId</c> real o
/// shadow, o el contrato <c>TenantId</c> de <c>AuditLogRecord</c>) NO coincide con el tenant del
/// contexto —o el contexto no tiene tenant—. Es el equivalente en ESCRITURA del
/// <c>WHERE FALSE</c> de lectura: el <c>SaveChanges</c> completo se rechaza SIN persistir nada
/// (fail-closed, nunca silencioso).
/// </summary>
/// <remarks>
/// <para>
/// Deriva de <see cref="InvalidOperationException"/> porque su causa raíz es SIEMPRE un defecto
/// de llamada/montaje (un caller que estampa una organización ajena, un contexto sin tenant
/// resuelto, o un contador invocado con el parámetro de otra organización): no es un resultado de
/// negocio (eso vive en <c>Result</c>) ni un fallo de persistencia del motor. Sube intacta desde
/// el interceptor y desde los contadores; ningún nivel la traduce a otro tipo (AGENTS §2).
/// </para>
/// </remarks>
public sealed class TenantWriteViolationException : InvalidOperationException
{
    public TenantWriteViolationException(string message)
        : base(message)
    {
    }
}
