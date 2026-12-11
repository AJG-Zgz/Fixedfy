import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import {
  AuthApiError,
  authApiErrorFromResponse,
  toAuthApiError,
} from './auth-errors';
import { sessionApiClient } from './session-client';

type AuthResponse = components['schemas']['AuthResponse'];
type LoginRequest = components['schemas']['LoginRequest'];
type ChangeOwnPasswordRequest = components['schemas']['ChangeOwnPasswordRequest'];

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

export interface LoginCredentials {
  readonly email: string;
  readonly password: string;
}

export interface AuthApi {
  readonly login: (credentials: LoginCredentials) => Promise<AuthTokens>;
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

function assertTokens(data: AuthResponse | undefined, response: Response): AuthTokens {
  if (data === undefined || typeof data['access-token'] !== 'string' || data['access-token'] === '') {
    throw new AuthApiError({ code: 'Unknown', status: response.status });
  }
  // `unknown` a propósito: un proxy sin el campo aditivo de 003 (no declarado por
  // el OpenAPI de 002) debe caer en `false`, nunca abrir el gate con basura.
  const requiredRaw: unknown = data['password-change-required'];
  return {
    accessToken: data['access-token'],
    expiresIn: data['expires-in'],
    passwordChangeRequired: requiredRaw === true,
  };
}

/** Construye la API auth sobre el cliente generado (inyectable en tests). */
export function createAuthApi(client: ApiClient): AuthApi {
  return {
    async login(credentials: LoginCredentials): Promise<AuthTokens> {
      try {
        const { data, error, response } = await client.POST('/api/v1/auth/login', {
          body: credentials satisfies LoginRequest,
        });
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
