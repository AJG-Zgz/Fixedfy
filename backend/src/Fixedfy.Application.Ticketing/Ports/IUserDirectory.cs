namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Directorio de usuarios en SOLO LECTURA para el ticketing (ISP, spec 006 D8). Ticketing NO
/// referencia a Identity (AGENTS §3, spec §3): Application consume este puerto propio y
/// Infrastructure (T3) lo implementa consultando los <c>Users</c> del esquema de tenancy —
/// SIEMPRE dentro del tenant solicitado. La implementación por joins en bloque para listas vive
/// en <see cref="IIncidentReadEnricher"/>; este puerto existe para la resolución PUNTUAL (p. ej.
/// el cuerpo 201 de creación que la Api compone en T4).
/// </summary>
/// <remarks>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: el <paramref name="organizationId"/> es
/// obligatorio y la implementación filtra por él — el email de un usuario de otro tenant es
/// indistinguible de uno inexistente (ambos devuelven <c>null</c>, sin oráculo). El D8 declara el
/// email dato INTERNO del tenant: nunca se expone fuera de él, ni viaja en eventos ni logs (sin
/// PII — el diff de auditoría usa ids, no emails).
/// </para>
/// </remarks>
public interface IUserDirectory
{
    /// <summary>
    /// Email del usuario DENTRO de la organización indicada (dato interno del tenant, D8), o
    /// <see langword="null"/> si el usuario no existe, no pertenece a esa organización o no tiene
    /// email resuelto. Solo lectura.
    /// </summary>
    Task<string?> GetEmailAsync(Guid userId, Guid organizationId, CancellationToken cancellationToken = default);
}
