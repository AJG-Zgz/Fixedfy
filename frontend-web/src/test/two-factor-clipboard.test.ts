import { afterEach, describe, expect, it, vi } from 'vitest';
import { copyTextToClipboard } from '../features/auth/two-factor/lib/clipboard';

/**
 * Helper defensivo de clipboard (WEB-01): material sensible (secreto/códigos)
 * escrito SOLO bajo petición explícita; debe degradar a `false` sin lanzar
 * cuando la API no existe (jsdom) o falla (permisos).
 */
afterEach(() => {
  vi.unstubAllGlobals();
});

describe('copyTextToClipboard (lib/clipboard)', () => {
  it('devuelve false cuando el entorno no expone navigator.clipboard', async () => {
    // jsdom no implementa la Clipboard API: el guard estrutural debe aguantar.
    await expect(copyTextToClipboard('secreto')).resolves.toBe(false);
  });

  it('escribe con writeText cuando el navegador lo provee', async () => {
    const writeText = vi.fn(() => Promise.resolve());
    vi.stubGlobal('navigator', { clipboard: { writeText } });

    await expect(copyTextToClipboard('ABCDE-12345')).resolves.toBe(true);
    expect(writeText).toHaveBeenCalledWith('ABCDE-12345');
  });

  it('un rechazo de permisos se traga como false (fallback manual en la UI)', async () => {
    vi.stubGlobal('navigator', {
      clipboard: { writeText: () => Promise.reject(new Error('NotAllowedError')) },
    });

    await expect(copyTextToClipboard('x')).resolves.toBe(false);
  });
});
