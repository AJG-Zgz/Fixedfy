using Fixedfy.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fixedfy.Infrastructure.Persistence;

/// <summary>
/// Sonda de preparación sobre <see cref="FixedfyDbContext"/>. Devuelve un booleano: no propaga
/// excepciones ni detalles del motor (cadena de conexión, host, usuario) hacia la respuesta
/// (OWASP ASVS: gestión de errores sin exposición de información interna).
/// </summary>
public sealed class DatabaseReadinessProbe(
    FixedfyDbContext dbContext,
    ILogger<DatabaseReadinessProbe> logger) : IDatabaseReadinessProbe
{
    /// <inheritdoc />
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await dbContext.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("El chequeo de base de datos excedió su tiempo límite.");
            return false;
        }
        catch (Exception ex)
        {
            // Solo el tipo: el mensaje de Npgsql puede contener host, puerto o usuario.
            logger.LogWarning("La base de datos no está disponible ({ErrorType}).", ex.GetType().Name);
            return false;
        }
    }
}
