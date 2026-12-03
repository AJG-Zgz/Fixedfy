/**
 * T8.1 — detección de idioma inicial (expo-localization + i18next).
 * `detectInitialLanguage` es pura sobre etiquetas BCP-47: se testea sin el
 * módulo nativo. Además se verifica que la instancia i18n resuelve las 6 keys
 * del spec 001 §7 tanto en ES como en EN (paridad de sets de keys = CI i18n-check).
 */
import {
  detectInitialLanguage,
  DEFAULT_LANGUAGE,
  i18n,
  SUPPORTED_LANGUAGES,
} from '@/i18n';

import en from '../src/i18n/locales/en.json';
import es from '../src/i18n/locales/es.json';

const SPEC_KEYS = [
  'app.title',
  'common.error.generic',
  'common.retry',
  'common.loading',
  'health.status.healthy',
  'health.status.degraded',
];

describe('detectInitialLanguage', () => {
  it.each([
    [['en'], 'en'],
    [['en-US'], 'en'],
    [['en-GB'], 'en'],
    [['es'], 'es'],
    [['es-MX'], 'es'],
    [['fr', 'en'], 'en'], // primera coincidente gana sobre no soportados
    [['fr', 'de'], DEFAULT_LANGUAGE], // nada soportado → ES por defecto
    [[], DEFAULT_LANGUAGE],
  ] as const)('tags %p → %p', (tags, expected) => {
    expect(detectInitialLanguage(tags)).toBe(expected);
  });

  it('solo soporta ES y EN', () => {
    expect(SUPPORTED_LANGUAGES).toEqual(['es', 'en']);
  });
});

describe('recursos i18n (spec 001 §7)', () => {
  const flatten = (obj: Record<string, unknown>, prefix = ''): string[] =>
    Object.entries(obj).flatMap(([k, v]) =>
      typeof v === 'object' && v !== null
        ? flatten(v as Record<string, unknown>, `${prefix}${k}.`)
        : [`${prefix}${k}`],
    );

  it('es.json y en.json tienen exactamente el mismo set de keys', () => {
    expect(flatten(es as Record<string, unknown>).sort()).toEqual(
      flatten(en as Record<string, unknown>).sort(),
    );
  });

  it.each(SPEC_KEYS)('la key %p existe y no está vacía en ambos idiomas', (key) => {
    expect(i18n.getFixedT('es')(key)).toBeTruthy();
    expect(i18n.getFixedT('en')(key)).toBeTruthy();
  });

  it('traduce health.status.healthy según idioma', () => {
    expect(i18n.getFixedT('es')('health.status.healthy')).toBe('Operativo');
    expect(i18n.getFixedT('en')('health.status.healthy')).toBe('Operational');
  });
});

describe('recursos i18n auth (spec 002 T6.4)', () => {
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
    'auth.errors.InvalidCredentials',
    'auth.errors.AccountLocked',
    'auth.errors.RateLimitExceeded',
    'auth.errors.RateLimiterUnavailable',
    'auth.errors.MissingRefreshToken',
    'auth.errors.InvalidRefreshToken',
    'auth.errors.RefreshExpired',
    'auth.errors.TokenReused',
    'auth.errors.NoActiveMembership',
    'auth.errors.ValidationFailed',
    'auth.errors.NetworkError',
    'auth.errors.Unknown',
  ];

  it.each(AUTH_KEYS)('la key %p existe y no está vacía en ambos idiomas', (key) => {
    expect(i18n.getFixedT('es')(key)).toBeTruthy();
    expect(i18n.getFixedT('en')(key)).toBeTruthy();
  });

  it('traduce el error de credenciales según idioma', () => {
    expect(i18n.getFixedT('es')('auth.errors.InvalidCredentials')).toBe(
      'Correo o contraseña incorrectos.',
    );
    expect(i18n.getFixedT('en')('auth.errors.InvalidCredentials')).toBe(
      'Incorrect email or password.',
    );
  });
});
