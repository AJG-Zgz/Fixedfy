import Constants from 'expo-constants';

/**
 * Resolución de la URL base de la API en móvil (spec 002, tarea 6.1).
 *
 * Origen SIEMPRE por configuración, nunca incrustado en el bundle con secretos:
 *   1. `expo.extra.apiBaseUrl` (app.json / app.config.ts / EAS secrets).
 *   2. `EXPO_PUBLIC_API_BASE_URL` (EXPO_PUBLIC_* se inlinea en build).
 *   3. Fallback de desarrollo a loopback, solo cuando `__DEV__`.
 *
 * Validación (baseline MASVS-NETWORK): solo `https:`; `http:` únicamente hacia
 * loopback (localhost, 127.0.0.1, [::1]) y solo en desarrollo. Se rechazan
 * URLs protocol-relative, con credenciales embebidas o esquemas no HTTP(S).
 */

const DEV_FALLBACK = 'http://localhost:7001';

const LOOPBACK_HOSTS: ReadonlySet<string> = new Set(['localhost', '127.0.0.1', '[::1]']);

const ABSOLUTE_HTTP_URL = /^(https?):\/\/([^/?#]+)(?:[/?#].*)?$/iu;

export interface ApiBaseUrlSources {
  /** Valor de `Constants.expoConfig?.extra` (inyectable en tests). */
  readonly extra?: unknown;
  /** Valor de `process.env.EXPO_PUBLIC_API_BASE_URL` (inyectable en tests). */
  readonly envValue?: string;
  /** `__DEV__` (inyectable en tests). */
  readonly isDev?: boolean;
}

function failureFor(candidate: string, isDev: boolean): string | undefined {
  if (candidate.startsWith('//')) {
    return 'es protocol-relative (hereda esquema y puede cruzar origen)';
  }
  const match = ABSOLUTE_HTTP_URL.exec(candidate);
  if (match === null) {
    return 'no es una URL absoluta http(s) parseable';
  }
  const scheme = match[1]?.toLowerCase();
  const authority = match[2] ?? '';
  if (authority === '') {
    return 'no define host';
  }
  if (authority.includes('@')) {
    return 'lleva credenciales embebidas (prohibido)';
  }
  const host = authority.replace(/:\d+$/u, '').toLowerCase();
  if (scheme === 'https') {
    return undefined;
  }
  if (!isDev) {
    return 'en producción solo se permite https: (TLS obligatorio)';
  }
  if (!LOOPBACK_HOSTS.has(host)) {
    return 'en desarrollo http: solo se permite hacia localhost, 127.0.0.1 o [::1]';
  }
  return undefined;
}

/**
 * Resuelve y valida la URL base. Pura respecto a sus fuentes (por defecto lee
 * `expo-constants` y `process.env`). Lanza si la configuración no es segura:
 * fallar en cerrado es preferible a enviar tráfico a un origen equivocado.
 */
export function resolveApiBaseUrl(sources: ApiBaseUrlSources = {}): string {
  const extra = sources.extra ?? Constants.expoConfig?.extra;
  const fromExtra =
    extra !== null && typeof extra === 'object'
      ? (extra as Record<string, unknown>)['apiBaseUrl']
      : undefined;
  const envValue = sources.envValue ?? process.env.EXPO_PUBLIC_API_BASE_URL;
  const isDev = sources.isDev ?? __DEV__;

  const raw =
    typeof fromExtra === 'string' && fromExtra.trim() !== ''
      ? fromExtra
      : typeof envValue === 'string'
        ? envValue
        : '';
  const candidate = raw.trim();

  if (candidate === '') {
    if (isDev) {
      return DEV_FALLBACK;
    }
    throw new Error(
      '[api-client] Falta apiBaseUrl: define expo.extra.apiBaseUrl o EXPO_PUBLIC_API_BASE_URL ' +
        '(https: obligatorio fuera de desarrollo).',
    );
  }

  const failure = failureFor(candidate, isDev);
  if (failure !== undefined) {
    throw new Error(
      `[api-client] apiBaseUrl inválida (${JSON.stringify(candidate)}): ${failure}. ` +
        'Usa https:// (o http://loopback solo en desarrollo).',
    );
  }

  return candidate.replace(/\/+$/u, '');
}
