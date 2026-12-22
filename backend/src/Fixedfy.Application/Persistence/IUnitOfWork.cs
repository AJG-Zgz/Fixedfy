namespace Fixedfy.Application.Persistence;

/// <summary>
/// Puerto transversal de persistencia (spec 016, D1/D2): el COMMIT del caso de uso deja de
/// vivir en los repositorios (<c>SaveChangesAsync</c> con lógica interna de estampado) y pasa a
/// ser una operación EXPLÍCITA de Application — un único punto de commit por caso de uso.
/// Ubicación deliberada en <c>Fixedfy.Application</c> (y no en <c>Application.Ticketing/Persistence</c>):
/// es un puerto de PLATAFORMA reutilizable por los demás bounded contexts (Identity, File,
/// Notification, Reporting migran en specs sucesivas — D1), exactamente como los puertos de
/// <c>Fixedfy.Application/Ports</c>; Ticketing lo consume por su referencia a este proyecto y la
/// implementación (<c>EfUnitOfWork</c>, T2) vive en Infrastructure sobre el <c>DbContext</c>
/// scoped compartido por todos los repos de la petición (AGENTS §2 DIP: sin <c>DbContext</c> ni
/// tipos de Infrastructure aquí).
/// </summary>
/// <remarks>
/// <para>
/// <b>Two flavors de commit (D2)</b>:
/// </para>
/// <list type="number">
/// <item>
/// <see cref="CommitAsync"/> — el commit NORMAL del caso de uso (patrón de 006/005/003: el save
/// vacía el contexto scoped compartido y confirma la transacción ambiente abierta por
/// participantes de infraestructura, p. ej. el <c>IReferenceCounter.TryIncrementAsync</c> de 006,
/// cuyo upsert entra en la MISMA transacción que el insert del agregado).
/// </item>
/// <item>
/// <see cref="BeginTransactionAsync"/> + <see cref="ITransactionScope"/> — la ruta
/// TRANSACCIONAL EXPLÍCITA (D2: round-robin de 007): abre la transacción del contexto y el
/// caso de uso la consume al final con <see cref="ITransactionScope.CommitAsync"/> (o la deshace
/// con <see cref="ITransactionScope.RollbackAsync"/> ante fallo). El <c>using</c> delimita la
/// ventana: todo lo que persista DENTRO del scope (contadores, guards de 007/017 vía
/// <c>ExecuteUpdate</c>, staging de repos) participa de esa MISMA transacción y el commit
/// singular es el del scope.
/// </item>
/// </list>
/// <para>
/// <b>Contrato de error del commit normal</b>: si existe un <see cref="ITransactionScope"/>
/// abierto por <see cref="BeginTransactionAsync"/> y todavía SIN consumir (ni commit ni
/// rollback), <see cref="CommitAsync"/> FALLA (implementación: <c>InvalidOperationException</c>)
/// — la transacción explícita pertenece a su scope y jamás se confirma por la puerta normal
/// (defensa contra el bug de "abrir transacción y confirmar por el otro canal"; T2 lo aplica).
/// </para>
/// <para>
/// <b>Sin magia de dispose (D2)</b>: dispose del UoW NUNCA confirma. El dispose de un
/// <see cref="ITransactionScope"/> sin consumir DESHACE la transacción subjacente (semántica
/// estándar de rollback al abandonar — el caso de uso abortado no deja escrituras a medio
/// camino, p. ej. un índice de round-robin consumido sin asignación); consumido (commit o
/// rollback explícitos), el dispose es no-op.
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §3/§15)</b>: el commit no altera las barreras de aislamiento
/// — en T2, el <c>SaveChangesInterceptor</c> fail-closed (D4) valida toda entidad
/// <c>Added</c>/<c>Modified</c> con <c>OrganizationId</c> contra el tenant del contexto ANTES de
/// persistir, de modo que un caller que estampe una organización ajena falla en el
/// <see cref="CommitAsync"/> sin escribir nada (US-2 de 016).
/// </para>
/// </remarks>
public interface IUnitOfWork
{
    /// <summary>
    /// Commit del caso de uso (flavor normal): ejecuta el pipeline de guardado del contexto
    /// compartido (en T2: estampado de hijas de la raíz + <c>SaveChanges</c> + traducción de
    /// violaciones de unicidad a las excepciones de dominio que Application ya captura, p. ej.
    /// <c>ReferenceConflictException</c> de 006) y confirma la transacción ambiente abierta, si
    /// la hay. Falla si existe un <see cref="ITransactionScope"/> abierto sin consumir (ver
    /// remarks).
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Abre la transacción del caso de uso y devuelve su scope (ruta transaccional explícita,
    /// D2). El caller DEBE consumir el scope con <c>using</c>:
    /// <c>await using var scope = await unitOfWork.BeginTransactionAsync(ct)</c> — commit al
    /// final (<see cref="ITransactionScope.CommitAsync"/>) o rollback en cada fallo posterior
    /// (<see cref="ITransactionScope.RollbackAsync"/>); el dispose cubre el caso excepcional con
    /// rollback (jamás commit). Los participantes de infraestructura (contadores de 006/007,
    /// guards de 017) que abren transacción ambiente de forma idempotente encuentran aquí la
    /// transacción YA abierta: participan del scope sin duplicarla.
    /// </summary>
    Task<ITransactionScope> BeginTransactionAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Ventana transaccional explícita de un caso de uso (spec 016, D2): resultado de
/// <see cref="IUnitOfWork.BeginTransactionAsync"/>. El <c>using</c> del caller delimita el
/// alcance; el commit del caso de uso es <see cref="CommitAsync"/> de ESTE scope (el UoW normal
/// falla mientras el scope siga abierto sin consumir) y el fallo se deshace con
/// <see cref="RollbackAsync"/>.
/// </summary>
public interface ITransactionScope : IAsyncDisposable
{
    /// <summary>
    /// Commit de la transacción del caso de uso (punto ÚNICO de commit en rutas transaccionales
    /// explícitas: p. ej. round-robin, donde el índice consumido por el contador y la asignación
    /// persistida por el guard se confirman JUNTOS o no se confirman).
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deshace la transacción del caso de uso: TODO lo escrito dentro del scope (consumo de
    /// contador, update condicional del guard, staging) se revierte — el estado observable
    /// queda como ANTES de abrir el scope (nada se publica ni se responde como éxito tras un
    /// rollback).
    /// </summary>
    Task RollbackAsync(CancellationToken cancellationToken = default);
}
