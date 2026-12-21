using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Files;

/// <summary>
/// Saneado del filename del part multipart ANTES del Domain (spec 008, D8): el nombre viaja en
/// una cabecera controlada por el cliente y puede contener rutas (<c>../</c>, <c>C:\</c>),
/// caracteres de control o basura con relleno. El VO <see cref="Fixedfy.Domain.Ticketing.ValueObjects.AttachmentFileName"/>
/// valida la forma RESULTANTE fail-closed (rechaza, nunca transforma); este servicio es la
/// TRANSFORMACIÓN defensiva que permite conservar nombres legítimos y neutralizar los hostiles.
/// Servicio PURO, sin E/S, testeable (helper del comando de subida).
/// </summary>
/// <remarks>
/// <para>
/// <b>Decisión documentada (T2)</b>: las reglas son, en orden:
/// <list type="number">
/// <item>Recorta espacios de los extremos.</item>
/// <item>Sustituye separadores de ruta (<c>/</c> y <c>\</c>) por <c>-</c>: la ruta desaparece
/// sin perder la legibilidad del nombre (<c>a/b/c.pdf</c> → <c>a-b-c.pdf</c>).</item>
/// <item>Colapsa secuencias de puntos (<c>..</c>, <c>...</c>) a UN punto: elimina segmentos de
/// traversing (<c>../x.pdf</c> → <c>..-x.pdf</c> → <c>.-x.pdf</c>) — el VO rechazaría cualquier
/// resto de <c>..</c>; aquí nunca lo hay.</item>
/// <item>Elimina caracteres de control (U+0000–U+001F y U+007F).</item>
/// <item>Recorta de nuevo, capar a 255 (<see cref="Fixedfy.Domain.Ticketing.ValueObjects.AttachmentFileName.MaxLength"/>).</item>
/// </list>
/// Si tras el proceso el nombre queda vacío (p. ej. <c>"../"</c> → <c>".-"</c> → recortado a
/// <c>".-"</c>... no vacío; <c>"   "</c> → vacío), devuelve cadena vacía y el VO responde
/// <c>AttachmentFileName.Empty</c> (fail-closed: la Api/T4 → 400). NUNCA lanza.
/// </para>
/// </remarks>
public static class FileNameSanitizer
{
    /// <summary>Caparón de longitud (el VO revalida; aquí se aplica para no propagar basura).</summary>
    public const int MaxLength = AttachmentFileName.MaxLength;

    public static string Sanitize(string? rawFileName)
    {
        if (string.IsNullOrWhiteSpace(rawFileName))
        {
            return string.Empty;
        }

        // 1) Recorte de espacios; 2) separadores de ruta → '-'; 3) colapso de puntos
        // (elimina '..' y cualquier tramo de puntos); 4) sin caracteres de control.
        var chars = rawFileName.Trim()
            .Replace('\\', '-')
            .Replace('/', '-')
            .ToCharArray();

        var builder = new System.Text.StringBuilder(chars.Length);
        var previousWasDot = false;
        foreach (var current in chars)
        {
            if (char.IsControl(current))
            {
                continue;
            }

            if (current == '.')
            {
                if (previousWasDot)
                {
                    continue; // colapsa la secuencia de puntos a un único '.'
                }

                previousWasDot = true;
                builder.Append('.');
                continue;
            }

            previousWasDot = false;
            builder.Append(current);
        }

        var sanitized = builder.ToString().Trim();

        return sanitized.Length <= MaxLength ? sanitized : sanitized[..MaxLength];
    }
}
