namespace Fixedfy.Application.Ports;

/// <summary>
/// Puerto del reloj de la aplicación: siempre UTC y sustituible en pruebas (AGENTS.md §4, spec delta
/// <c>data-platform</c> "Convenciones de datos definidas"). Las capas internas reciben el tiempo por
/// esta abstracción en lugar de leer el reloj del sistema, de modo que cualquier marca de tiempo es
/// determinista en un test y única en producción.
/// </summary>
/// <remarks>
/// Solo expone <c>UtcNow</c>: no hay <c>Now</c> local que pueda colarse en una entidad ni un índice
/// temporal. La implementación con el reloj del sistema vive en Infrastructure (dependencias hacia
/// dentro, AGENTS.md §2); el acceso a datos y las migraciones siguen siendo terreno de 3.4.
/// </remarks>
public interface IDateTimeProvider
{
    /// <summary>Instante actual en UTC (<see cref="DateTimeOffset"/> con offset cero).</summary>
    DateTimeOffset UtcNow { get; }
}
