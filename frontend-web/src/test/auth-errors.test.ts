import { describe, expect, it } from 'vitest';
import {
  AUTH_ERROR_CODES,
  authErrorKey,
  parseRetryAfterSeconds,
} from '../features/auth/api/auth-errors';

/** Utilidades del contrato de error auth: claves i18n y espera de reintento. */
describe('auth-errors', () => {
  it('todo código conocido apunta a su key auth.errors.*', () => {
    for (const code of AUTH_ERROR_CODES) {
      expect(authErrorKey(code)).toBe(`auth.errors.${code}`);
    }
  });

  it('un código desconocido cae en auth.errors.Unknown (sin interpolar el código)', () => {
    expect(authErrorKey('AlgoRaro')).toBe('auth.errors.Unknown');
  });

  it('interpreta retry-after-seconds numérico y cabeceras en segundos', () => {
    expect(parseRetryAfterSeconds(900)).toBe(900);
    expect(parseRetryAfterSeconds('120')).toBe(120);
    expect(parseRetryAfterSeconds(' 30 ')).toBe(30);
  });

  it('interpreta Retry-After como HTTP-date', () => {
    const now = Date.parse('2026-12-03T12:00:00Z');
    const date = new Date(now + 60_000).toUTCString();
    expect(parseRetryAfterSeconds(date, now)).toBe(60);
    expect(parseRetryAfterSeconds(date, now + 120_000)).toBe(0);
  });

  it('valores vacíos, no numéricos o no positivos no producen espera', () => {
    expect(parseRetryAfterSeconds(null)).toBeNull();
    expect(parseRetryAfterSeconds(undefined)).toBeNull();
    expect(parseRetryAfterSeconds('')).toBeNull();
    expect(parseRetryAfterSeconds('   ')).toBeNull();
    expect(parseRetryAfterSeconds('0')).toBeNull();
    expect(parseRetryAfterSeconds(0)).toBeNull();
    expect(parseRetryAfterSeconds(Number.NaN)).toBeNull();
    expect(parseRetryAfterSeconds('no-es-una-fecha')).toBeNull();
  });
});
