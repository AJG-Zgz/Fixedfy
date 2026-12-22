import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  ATTACHMENT_DOWNLOAD_FALLBACK_FILENAME,
  formatAttachmentSize,
  isSafeImageContentType,
  saveAttachmentBlob,
} from '../features/incidents/lib/incident-attachments';

/**
 * Helpers de presentación de adjuntos (spec 008 §6, T5 web): allowlist de
 * preview D5 (fail-closed — SOLO las cuatro imágenes canónicas), tamaño legible
 * KB/MB localizado y guardado del blob vía `<a download>` con nombre saneado y
 * revoke diferido (en jsdom no hay descargas reales: se observa el click del
 * anchor con un spy, patrón `privacy-download.test.ts`).
 */

describe('isSafeImageContentType (D5: inline solo imágenes seguras)', () => {
  it('acepta EXACTAMENTE los cuatro content-types canónicos de la allowlist', () => {
    expect(isSafeImageContentType('image/png')).toBe(true);
    expect(isSafeImageContentType('image/jpeg')).toBe(true);
    expect(isSafeImageContentType('image/gif')).toBe(true);
    expect(isSafeImageContentType('image/webp')).toBe(true);
  });

  it('normaliza mayúsculas y espacios del contrato', () => {
    expect(isSafeImageContentType(' IMAGE/PNG ')).toBe(true);
  });

  it('rechaza todo lo demás (fail-closed): svg/html/office/documentos/vacíos', () => {
    expect(isSafeImageContentType('image/svg+xml')).toBe(false);
    expect(isSafeImageContentType('text/html')).toBe(false);
    expect(isSafeImageContentType('application/pdf')).toBe(false);
    expect(isSafeImageContentType('application/octet-stream')).toBe(false);
    expect(isSafeImageContentType('')).toBe(false);
    expect(isSafeImageContentType(undefined)).toBe(false);
  });
});

describe('formatAttachmentSize (tamaño legible KB/MB)', () => {
  it('bytes exactos bajo 1 KB', () => {
    expect(formatAttachmentSize(0, 'es')).toBe('0 B');
    expect(formatAttachmentSize(512, 'es')).toBe('512 B');
    expect(formatAttachmentSize(1023, 'es')).toBe('1023 B');
  });

  it('KB y MB con separador decimal localizado (base 1024)', () => {
    expect(formatAttachmentSize(2048, 'es')).toBe('2 KB');
    expect(formatAttachmentSize(1536, 'es')).toBe('1,5 KB');
    expect(formatAttachmentSize(1_500_000, 'es')).toBe('1,4 MB');
    expect(formatAttachmentSize(1_500_000, 'en')).toBe('1.4 MB');
    expect(formatAttachmentSize(10 * 1024 * 1024, 'es')).toBe('10 MB');
  });

  it('valores ausentes o no numéricos → null (contrato defensivo, sin crudo)', () => {
    expect(formatAttachmentSize(undefined, 'es')).toBeNull();
    expect(formatAttachmentSize(Number.NaN, 'es')).toBeNull();
    expect(formatAttachmentSize(-1, 'es')).toBeNull();
    expect(formatAttachmentSize(Number.POSITIVE_INFINITY, 'es')).toBeNull();
  });
});

describe('saveAttachmentBlob (blob → <a download> autenticado, D5/Enmienda 1)', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('dispara la descarga con el nombre SANEADO y libera la object-URL tras el retardo', () => {
    vi.useFakeTimers();
    const blob = new Blob(['%PDF-1.4'], { type: 'application/pdf' });
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:attachment-fake');
    const revokeSpy = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    // El click real intentaría navegar (jsdom: "not implemented"); se intercepta
    // y se inspecciona el anchor creado por la librería.
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);

    // Nombre con caracteres de control, comillas y punto y coma (input no
    // confiable defensa en profundidad aunque el backend ya lo saneó, D8).
    saveAttachmentBlob(blob, 'informe"junio;.pdf');

    expect(clickSpy).toHaveBeenCalledTimes(1);
    expect(createSpy).toHaveBeenCalledWith(blob);
    const anchor = clickSpy.mock.instances[0] as HTMLAnchorElement;
    expect(anchor.download).toBe('informejunio.pdf');
    expect(anchor.href).toBe('blob:attachment-fake');
    // El anchor es temporal: ya no queda en el documento.
    expect(document.querySelector('a[download]')).toBeNull();
    // El revoke NO es síncrono (los navegadores pueden abortar la descarga).
    expect(revokeSpy).not.toHaveBeenCalled();
    vi.advanceTimersByTime(2000);
    expect(revokeSpy).toHaveBeenCalledWith('blob:attachment-fake');
  });

  it('nombre vacío tras sanear → fallback fijo del feature', () => {
    vi.useFakeTimers();
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:fallback');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);

    saveAttachmentBlob(new Blob(['x']), ';;"');

    const anchor = clickSpy.mock.instances[0] as HTMLAnchorElement;
    expect(anchor.download).toBe(ATTACHMENT_DOWNLOAD_FALLBACK_FILENAME);
  });

  it('WEB-003: fuerza el BASENAME — `../x` y `..\\x` descargan `x` sin separadores', () => {
    vi.useFakeTimers();
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:basename');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);

    // El nombre es input no confiable aunque el backend lo saneó (D8): ni la
    // travesía unix `../`, ni la windows `..\`, ni una ruta absoluta pueden
    // escribir fuera del directorio de descargas (misma regla que privacy).
    const casos: ReadonlyArray<readonly [string, string]> = [
      ['../x', 'x'],
      ['..\\x', 'x'],
      ['/etc/passwd', 'passwd'],
      ['C:\\Users\\objetivo\\informe.pdf', 'informe.pdf'],
      // Sin restos tras el último separador → fallback del feature.
      ['ruta/al/directorio/', ATTACHMENT_DOWNLOAD_FALLBACK_FILENAME],
    ];
    casos.forEach(([entrada, esperado], indice) => {
      saveAttachmentBlob(new Blob(['x']), entrada);
      const anchor = clickSpy.mock.instances[indice] as HTMLAnchorElement;
      expect(anchor.download).toBe(esperado);
    });
  });
});
