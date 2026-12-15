import { createApiClient, type FixedfyApiClient } from '@/api-client';
import { resolveApiBaseUrl } from '@/api-client/config';
import type { components } from '@/api-client/schema';

import {
  AuthApiError,
  authApiErrorFromResponse,
  toAuthApiError,
} from './auth-errors';

// Tipos del contrato generados desde `fixtures/swagger.sample.json` (spec 004
// US-2 incluido: el fixture móvil espeja el delta 2FA de auth del fixture web).
type AuthResponse = components['schemas']['AuthResponse'];
type TwoFactorChallengeResponse = components['schemas']['TwoFactorChallengeResponse'];
type LoginResponseBody = AuthResponse | TwoFactorChallengeResponse;
type LoginRequest = components['schemas']['LoginRequest'];
type TwoFactorVerifyRequest = components['schemas']['TwoFactorVerifyRequest'];

export interface AuthTokens {
  /** JWT de acceso; SOLO vive en memoria / SecureStore, nunca en el cuerpo del refresh. */
  readonly accessToken: string;
  /** Vida del access token en segundos. */
  readonly expiresIn: number;
}

/**
 * Desafío emitido por `POST /auth/login` con 2FA activado (spec 004 US-2). El
 * `twoFactorToken` es opaco, de un solo propósito y una sola vista: SOLO vive
 * en memoria del flujo de login (nunca en SecureStore ni en storage
 * persistente; si la app muere a mitad del challenge → re-login completo).
 */
export interface TwoFactorChallenge {
  readonly twoFactorToken: string;
  /** TTL del desafío en segundos (contrato: 300). */
  readonly expiresIn: number;
}

/**
 * Resultado discriminado de `POST /auth/login` (patrón WEB-01): sesión completa
 * o desafío de segundo factor SIN tokens. Se discrimina por la PRESENCIA de
 * `two-factor-token` (defensivo: un proxy antiguo sin el campo aditivo cae
 * siempre en `session`).
 */
export type LoginResult =
  | { readonly kind: 'session'; readonly tokens: AuthTokens }
  | { readonly kind: 'two-factor-challenge'; readonly challenge: TwoFactorChallenge };

export interface LoginCredentials {
  readonly email: string;
  readonly password: string;
}

export interface AuthApi {
  readonly login: (credentials: LoginCredentials) => Promise<LoginResult>;
  /**
   * POST /api/v1/auth/2fa/verify (US-2): canjea el desafío por la sesión
   * completa (mismo cuerpo que un login normal + cookie refresh). El `code`
   * admite TOTP de 6 dígitos o código de recuperación `xxxxx-xxxxx`.
   * Excluido del ciclo 401→refresh en `createApiClient`.
   */
  readonly verifyTwoFactor: (twoFactorToken: string, code: string) => Promise<AuthTokens>;
  readonly refresh: () => Promise<AuthTokens>;
  readonly logout: (allDevices?: boolean) => Promise<void>;
}

function assertTokens(data: LoginResponseBody | undefined, response: Response): AuthTokens {
  // Defensa en runtime: si el cuerpo llegara sin `access-token` (p. ej. un
  // proxy que reenvía el cuerpo de desafío a esta rama), es contrato roto.
  if (
    data === undefined ||
    !('access-token' in data) ||
    typeof data['access-token'] !== 'string' ||
    data['access-token'] === ''
  ) {
    throw new AuthApiError({ code: 'Unknown', status: response.status });
  }
  return { accessToken: data['access-token'], expiresIn: data['expires-in'] };
}

/**
 * Decodifica el 200 de login: `two-factor-token` presente ⇒ desafío US-2 (sin
 * sesión); en otro caso, sesión del contrato 002. El `in` estrecha la unión
 * generada `AuthResponse | TwoFactorChallengeResponse` (patrón WEB-01).
 */
function parseLoginResult(data: LoginResponseBody | undefined, response: Response): LoginResult {
  if (data !== undefined && 'two-factor-token' in data) {
    const token: unknown = data['two-factor-token'];
    if (typeof token === 'string' && token !== '') {
      const expiresIn: unknown = data['expires-in'];
      return {
        kind: 'two-factor-challenge',
        challenge: {
          twoFactorToken: token,
          // TTL del contrato (300 s): un proxy sin el número no deja un
          // desafío sin caducidad conocida en la UI.
          expiresIn: typeof expiresIn === 'number' && Number.isFinite(expiresIn) ? expiresIn : 300,
        },
      };
    }
  }
  return { kind: 'session', tokens: assertTokens(data, response) };
}

/** Construye la API auth sobre el cliente generado (inyectable en tests). */
export function createAuthApi(client: FixedfyApiClient): AuthApi {
  return {
    async login(credentials: LoginCredentials): Promise<LoginResult> {
      try {
        const { data, error, response } = await client.POST('/api/v1/auth/login', {
          body: credentials satisfies LoginRequest,
        });
        if (response.ok) {
          return parseLoginResult(data, response);
        }
        throw authApiErrorFromResponse(error, response);
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async verifyTwoFactor(twoFactorToken: string, code: string): Promise<AuthTokens> {
      try {
        // La identidad sale del challenge (opaco), nunca del cuerpo: aquí solo
        // viajan el token del desafío y el código TOTP/recuperación.
        const body: TwoFactorVerifyRequest = { 'two-factor-token': twoFactorToken, code };
        const { data, error, response } = await client.POST('/api/v1/auth/2fa/verify', { body });
        if (response.ok) {
          return assertTokens(data, response);
        }
        // 400/401 uniforme/403 Locked/429 viajan tal cual al challenge (la
        // ruta está excluida del ciclo refresh en `createApiClient`).
        throw authApiErrorFromResponse(error, response);
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async refresh(): Promise<AuthTokens> {
      try {
        // Sin cuerpo: el refresh token viaja exclusivamente en la cookie httpOnly.
        const { data, error, response } = await client.POST('/api/v1/auth/refresh');
        if (response.ok) {
          return assertTokens(data, response);
        }
        throw authApiErrorFromResponse(error, response);
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async logout(allDevices = false): Promise<void> {
      try {
        const { error, response } = await client.POST('/api/v1/auth/logout', {
          params: { query: { all: allDevices } },
        });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

/**
 * Cliente único de auth con la URL validada por configuración y cookies de
 * sesión (`credentials: 'include'`). Los interceptores de 401/refresh viven en
 * `createApiClient` y leen el puente registrado por `auth-service`.
 */
const defaultClient = createApiClient({ baseUrl: resolveApiBaseUrl() });

export const authApi: AuthApi = createAuthApi(defaultClient);
