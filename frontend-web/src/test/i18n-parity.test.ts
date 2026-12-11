import { describe, expect, it } from 'vitest';
import { AUTH_ERROR_CODES } from '../features/auth/api/auth-errors';
import { CHANGE_PASSWORD_ERROR_CODES } from '../features/auth/api/change-password-errors';
import { USERS_ERROR_CODES } from '../features/users/api/users-errors';
import en from '../i18n/locales/en.json';
import es from '../i18n/locales/es.json';

/**
 * T7.3 — paridad de keys ES/EN. Espejo local del job CI 9.2 (design.md dec. 9:
 * compara SETS de keys, ausentes Y sobrantes) y del set exacto de specs/001 §7
 * ampliado con el namespace `auth` de identity-auth (tareas 5.1–5.5) y con las
 * raíces `nav`, `passwordPolicy`, `changePassword` y `users` de specs/003 (T7).
 */
const BASE_KEYS = [
  'app.title',
  'common.error.generic',
  'common.loading',
  'common.retry',
  'health.status.degraded',
  'health.status.healthy',
];

const AUTH_KEYS = [
  'auth.title',
  'auth.subtitle',
  'auth.email',
  'auth.password',
  'auth.submit',
  'auth.submitting',
  'auth.retryInSeconds',
  'auth.validation.emailInvalid',
  'auth.validation.passwordRequired',
  ...AUTH_ERROR_CODES.map((code) => `auth.errors.${code}`),
];

// spec 003 (T7): navegación del shell autenticado.
const NAV_KEYS = ['nav.home', 'nav.label'];

// Espejo local de la política del VO `Password` (mensajes zod compartidos por
// invitación y cambio propio).
const PASSWORD_POLICY_KEYS = [
  'passwordPolicy.hint',
  'passwordPolicy.tooShort',
  'passwordPolicy.tooLong',
  'passwordPolicy.uppercase',
  'passwordPolicy.lowercase',
  'passwordPolicy.digit',
  'passwordPolicy.symbol',
];

const CHANGE_PASSWORD_KEYS = [
  'changePassword.title',
  'changePassword.subtitle',
  'changePassword.currentPassword',
  'changePassword.newPassword',
  'changePassword.submit',
  'changePassword.submitting',
  'changePassword.retryInSeconds',
  'changePassword.validation.currentRequired',
  'changePassword.validation.newRequired',
  ...CHANGE_PASSWORD_ERROR_CODES.map((code) => `changePassword.errors.${code}`),
];

const USERS_KEYS = [
  'users.title',
  'users.subtitle',
  'users.email',
  'users.initialPassword',
  'users.invite',
  'users.inviting',
  'users.inviteTitle',
  'users.inviteSuccess',
  'users.rolePlaceholder',
  'users.activate',
  'users.deactivate',
  'users.deactivateConfirm',
  'users.confirm',
  'users.cancel',
  'users.applyRole',
  'users.empty',
  'users.unknownDate',
  'users.notApplicable',
  'users.accessDenied',
  'users.paginationSummary',
  'users.previousPage',
  'users.nextPage',
  'users.pageSize',
  'users.retryInSeconds',
  'users.manageActivated',
  'users.manageDeactivated',
  'users.manageRoleChanged',
  'users.role.label',
  'users.role.TenantAdmin',
  'users.role.Agent',
  'users.role.Reporter',
  'users.role.unknown',
  'users.status.invited',
  'users.status.active',
  'users.status.deactivated',
  'users.status.unknown',
  'users.columns.email',
  'users.columns.role',
  'users.columns.status',
  'users.columns.createdAt',
  'users.columns.activatedAt',
  'users.columns.actions',
  'users.validation.emailInvalid',
  'users.validation.roleRequired',
  'users.validation.passwordRequired',
  ...USERS_ERROR_CODES.map((code) => `users.errors.${code}`),
];

const EXPECTED_KEYS = [
  ...BASE_KEYS,
  ...AUTH_KEYS,
  ...NAV_KEYS,
  ...PASSWORD_POLICY_KEYS,
  ...CHANGE_PASSWORD_KEYS,
  ...USERS_KEYS,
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

  it('es.json contiene exactamente las keys base + auth + tenancy (003)', () => {
    expect(esKeys).toEqual(EXPECTED_KEYS);
  });

  it('en.json contiene exactamente las keys base + auth + tenancy (003)', () => {
    expect(enKeys).toEqual(EXPECTED_KEYS);
  });

  it('todo código de error auth tiene traducción ES y EN', () => {
    for (const code of AUTH_ERROR_CODES) {
      expect(es.auth.errors).toHaveProperty(code);
      expect(en.auth.errors).toHaveProperty(code);
    }
  });

  it('todo código de error de change-password y users tiene traducción ES y EN', () => {
    for (const code of CHANGE_PASSWORD_ERROR_CODES) {
      expect(es.changePassword.errors).toHaveProperty(code);
      expect(en.changePassword.errors).toHaveProperty(code);
    }
    for (const code of USERS_ERROR_CODES) {
      expect(es.users.errors).toHaveProperty(code);
      expect(en.users.errors).toHaveProperty(code);
    }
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
