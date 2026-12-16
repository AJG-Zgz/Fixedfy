import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  EXPORT_FALLBACK_FILENAME,
  downloadBlob,
  filenameFromContentDisposition,
} from '../features/privacy/lib/download';

/**
 * Librería de descarga RGPD (WEB-02/T8): parseo defensivo de `Content-Disposition`
 * (cabecera NO confiable: nunca se usa cruda) y guardado del blob vía `<a
 * download>`. En jsdom no hay descargas reales: se observa el click del anchor
 * con un spy (sin navegación efectiva) y el revoke diferido con timers falsos.
 */
describe('filenameFromContentDisposition (WEB-02)', () => {
  it('extrae el nombre entre comillas', () => {
    expect(
      filenameFromContentDisposition('attachment; filename="fixedfy-data-20261215.json"'),
    ).toBe('fixedfy-data-20261215.json');
  });

  it('extrae el nombre sin comillas', () => {
    expect(filenameFromContentDisposition('attachment; filename=fixedfy-data-20261215.json')).toBe(
      'fixedfy-data-20261215.json',
    );
  });

  it('da prioridad a filename* (RFC 5987) con charset y porcentaje decodificado', () => {
    expect(
      filenameFromContentDisposition("attachment; filename=\"es.json\"; filename*=UTF-8''datos%20personales.json"),
    ).toBe('datos personales.json');
  });

  it('sanea rutas inyectadas: conserva solo el basename', () => {
    expect(filenameFromContentDisposition('attachment; filename="../../pwn/evil.json"')).toBe(
      'evil.json',
    );
    expect(filenameFromContentDisposition('attachment; filename="..\\..\\evil.json"')).toBe(
      'evil.json',
    );
  });

  it('elimina caracteres de control y comillas residuales', () => {
    // El valor entrecomillado termina en la primera comilla: `da\0ta` → `data`.
    expect(filenameFromContentDisposition('attachment; filename="da\u0000ta";x.json"')).toBe(
      'data',
    );
  });

  it('devuelve null sin cabecera, sin parámetro de nombre o con valor vacío', () => {
    expect(filenameFromContentDisposition(null)).toBeNull();
    expect(filenameFromContentDisposition('attachment')).toBeNull();
    expect(filenameFromContentDisposition('attachment; filename=""')).toBeNull();
    expect(filenameFromContentDisposition('attachment; filename=   ')).toBeNull();
  });
});

describe('downloadBlob (WEB-02)', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('dispara la descarga con el nombre dado y libera la object-URL tras el retardo', () => {
    vi.useFakeTimers();
    const blob = new Blob(['{}'], { type: 'application/json' });
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:export-fake');
    const revokeSpy = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    // El click real intentaría navegar (jsdom: "not implemented"); se intercepta
    // y se inspecciona el anchor creado por la librería.
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);

    downloadBlob(blob, 'fixedfy-data-20261215.json');

    expect(clickSpy).toHaveBeenCalledTimes(1);
    expect(createSpy).toHaveBeenCalledWith(blob);
    const anchor = clickSpy.mock.instances[0] as HTMLAnchorElement;
    expect(anchor.download).toBe('fixedfy-data-20261215.json');
    expect(anchor.href).toBe('blob:export-fake');
    // El anchor es temporal: ya no queda en el documento.
    expect(document.querySelector('a[download]')).toBeNull();
    // El revoke NO es síncrono (los navegadores pueden abortar la descarga).
    expect(revokeSpy).not.toHaveBeenCalled();
    vi.advanceTimersByTime(2000);
    expect(revokeSpy).toHaveBeenCalledWith('blob:export-fake');
  });

  it('el fallback del contrato es fixedfy-data.json', () => {
    expect(EXPORT_FALLBACK_FILENAME).toBe('fixedfy-data.json');
  });
});
