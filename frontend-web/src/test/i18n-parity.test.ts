import { describe, expect, it } from 'vitest';
import en from '../i18n/locales/en.json';
import es from '../i18n/locales/es.json';

/**
 * T7.3 — paridad de keys ES/EN. Espejo local del job CI 9.2 (design.md dec. 9:
 * compara SETS de keys, ausentes Y sobrantes) y del set exacto de specs/001 §7.
 */
const EXPECTED_KEYS = [
  'app.title',
  'common.error.generic',
  'common.loading',
  'common.retry',
  'health.status.degraded',
  'health.status.healthy',
].sort();

type JsonTree = Record<string, unknown>;

/** Aplana un objeto JSON anidado a claves punteadas (hojas = string). */
function flattenKeys(value: JsonTree, prefix = ''): string[] {
  const keys: string[] = [];
  for (const [childKey, childValue] of Object.entries(value)) {
    const dottedKey = prefix === '' ? childKey : `${prefix}.${childKey}`;
    if (typeof childValue === 'string') {
      keys.push(dottedKey);
    } else if (childValue !== null && typeof childValue === 'object') {
      keys.push(...flattenKeys(childValue as JsonTree, dottedKey));
    } else {
      keys.push(`${dottedKey}!<no-string>`);
    }
  }
  return keys;
}

function leafValues(value: JsonTree, prefix = ''): Array<[string, string]> {
  const leaves: Array<[string, string]> = [];
  for (const [childKey, childValue] of Object.entries(value)) {
    const dottedKey = prefix === '' ? childKey : `${prefix}.${childKey}`;
    if (typeof childValue === 'string') {
      leaves.push([dottedKey, childValue]);
    } else if (childValue !== null && typeof childValue === 'object') {
      leaves.push(...leafValues(childValue as JsonTree, dottedKey));
    }
  }
  return leaves;
}

describe('paridad de keys i18n (T7.3, espejo del job CI 9.2)', () => {
  const esKeys = flattenKeys(es).sort();
  const enKeys = flattenKeys(en).sort();

  it('es.json contiene exactamente las 6 keys de specs/001 §7', () => {
    expect(esKeys).toEqual(EXPECTED_KEYS);
  });

  it('en.json contiene exactamente las 6 keys de specs/001 §7', () => {
    expect(enKeys).toEqual(EXPECTED_KEYS);
  });

  it('los sets es/en coinciden (ni keys ausentes ni sobrantes)', () => {
    expect(esKeys.filter((key) => !enKeys.includes(key))).toEqual([]);
    expect(enKeys.filter((key) => !esKeys.includes(key))).toEqual([]);
  });

  it('ninguna hoja está vacía y los valores EN/ES difieren salvo el nombre propio', () => {
    const esLeaves = new Map(leafValues(es));
    const enLeaves = new Map(leafValues(en));
    for (const key of EXPECTED_KEYS) {
      const esValue = esLeaves.get(key);
      const enValue = enLeaves.get(key);
      expect(esValue, `valor ES para ${key}`).toBeTruthy();
      expect(enValue, `valor EN para ${key}`).toBeTruthy();
      // app.title es marca ("Fixedfy") en ambos idiomas; el resto debe traducirse.
      if (key !== 'app.title') {
        expect(esValue).not.toBe(enValue);
      }
    }
  });
});
