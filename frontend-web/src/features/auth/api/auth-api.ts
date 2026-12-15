import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import {
  AuthApiError,
  authApiErrorFromResponse,
  toAuthApiError,
} from './auth-errors';
import { sessionApiClient } from './session-client';

type AuthResponse = components['schemas']['AuthResponse'];
type LoginResponseBody = AuthResponse | components['schemas']['TwoFactorChallengeResponse'];
type LoginRequest = components['schemas']['LoginRequest'];
type ChangeOwnPasswordRequest = components['schemas']['ChangeOwnPasswordRequest'];
type TwoFactorVerifyRequest = components['schemas']['TwoFactorVerifyRequest'];

export interface AuthTokens {
  /** JWT de acceso; SOLO vive en memoria (Zustand), nunca en Web Storage. */
  readonly accessToken: string;
  readonly expiresIn: number;
  /**
   * US-6 (spec 003): `password-change-required` del login/refresh. Mientras sea
   * `true`, el gate bloquea la app y fuerza `/change-password` (H6).
   */
  readonly passwordChangeRequired: boolean;
}

/**
 * US-2 (spec 004): desafío emitido por `POST /auth/login` cuando el usuario tiene
 * 2FA. El `two-factor-token` es opaco, de un solo propósito y una sola vista:
 * SOLO vive en memoria (store) mientras dura el flujo; un login nuevo lo
 * invalida en BD. Nunca se persiste en Web Storage ni se loguea.
 */
export interface TwoFactorChallenge {
  readonly twoFactorToken: string;
  readonly expiresIn: number;
}

/**
 * Resultado discriminado de `POST /auth/login`: sesión completa (contrato
 * 002/003 + `two-factor-required: false`) o desafío de segundo factor SIN
 * tokens (spec 004 US-2). Se discrimina por la presencia de `two-factor-token`
 * (defensivo: un proxy sin el campo aditivo cae siempre en `session`).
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
   */
  readonly verifyTwoFactor: (twoFactorToken: string, code: string) => Promise<AuthTokens>;
  readonly refresh: () => Promise<AuthTokens>;
  readonly logout: (allDevices?: boolean) => Promise<void>;
  /**
   * POST /api/v1/me/change-password (US-6). Identidad SOLO del access token; el
   * cuerpo del cliente no lleva ids. `204` = cambio correcto (gate liberado por
   * el backend); `429` llega con `Retry-After` traducible en la UI.
   */
  readonly changeOwnPassword: (currentPassword: string, newPassword: string) => Promise<void>;
}

/** Cliente único de auth: misma base validada (BE-10) + cookie httpOnly. */
const defaultClient = sessionApiClient;

function assertTokens(data: LoginResponseBody | undefined, response: Response): AuthTokens {
  // Unión login: puede llegar el cuerpo de desafío (sin `access-token`) si el
  // proxy lo reenvía aquí; se trata como contrato roto (`Unknown`), no como sesión.
  if (
    data === undefined ||
    !('access-token' in data) ||
    typeof data['access-token'] !== 'string' ||
    data['access-token'] === ''
  ) {
    throw new AuthApiError({ code: 'Unknown', status: response.status });
  }
  // `unknown` a propósito: un proxy sin el campo aditivo de 003 (no declarado por
  // el OpenAPI de 002) debe caer en `false`, nunca abrir el gate con basura.
  const requiredRaw: unknown = 'password-change-required' in data ? data['password-change-required'] : undefined;
  return {
    accessToken: data['access-token'],
    expiresIn: data['expires-in'],
    passwordChangeRequired: requiredRaw === true,
  };
}

/**
 * Decodifica la respuesta 200 de login: `two-factor-token` presente ⇒ desafío
 * US-2 (sin tokens); en otro caso, sesión del contrato 002/003. La discriminación
 * es por presencia (no por `two-factor-required`): un proxy antiguo sin el campo
 * aditivo sigue produciendo sesión válida.
 */
function parseLoginResult(data: LoginResponseBody | undefined, response: Response): LoginResult {
  // `in` estecha la unión al cuerpo de desafío (el `AuthResponse` no tiene el campo).
  if (data !== undefined && 'two-factor-token' in data) {
    const token: unknown = data['two-factor-token'];
    if (typeof token === 'string' && token !== '') {
      const expiresIn: unknown = data['expires-in'];
      return {
        kind: 'two-factor-challenge',
        challenge: {
          twoFactorToken: token,
          // TTL del contrato (300 s); un proxy sin el número no deja desafío sin caducidad.
          expiresIn: typeof expiresIn === 'number' && Number.isFinite(expiresIn) ? expiresIn : 300,
        },
      };
    }
  }
  return { kind: 'session', tokens: assertTokens(data, response) };
}

/** Construye la API auth sobre el cliente generado (inyectable en tests). */
export function createAuthApi(client: ApiClient): AuthApi {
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
        const body: TwoFactorVerifyRequest = {
          'two-factor-token': twoFactorToken,
          code,
        };
        // Ruta anónima con cookie NO: verify no lee la cookie refresh; la emite.
        // Su 401 uniforme/403 Locked/429 viajan tal cual al challenge (sin
        // ciclo refresh: `auth/2fa/verify` está en AUTH_ENDPOINTS del middleware).
        const { data, error, response } = await client.POST('/api/v1/auth/2fa/verify', { body });
        if (response.ok) {
          return assertTokens(data, response);
        }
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

    async changeOwnPassword(currentPassword: string, newPassword: string): Promise<void> {
      try {
        const body: ChangeOwnPasswordRequest = {
          'current-password': currentPassword,
          'new-password': newPassword,
        };
        const { error, response } = await client.POST('/api/v1/me/change-password', { body });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

export const authApi: AuthApi = createAuthApi(defaultClient);
