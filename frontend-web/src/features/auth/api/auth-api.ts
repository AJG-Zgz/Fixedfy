import { createApiClient, type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import {
  AuthApiError,
  authApiErrorFromResponse,
  toAuthApiError,
} from './auth-errors';
import { createSessionFetch } from './auth-middleware';

type AuthResponse = components['schemas']['AuthResponse'];
type LoginRequest = components['schemas']['LoginRequest'];

export interface AuthTokens {
  /** JWT de acceso; SOLO vive en memoria (Zustand), nunca en Web Storage. */
  readonly accessToken: string;
  readonly expiresIn: number;
}

export interface LoginCredentials {
  readonly email: string;
  readonly password: string;
}

export interface AuthApi {
  readonly login: (credentials: LoginCredentials) => Promise<AuthTokens>;
  readonly refresh: () => Promise<AuthTokens>;
  readonly logout: (allDevices?: boolean) => Promise<void>;
}

/** Cliente único de auth: misma base validada (BE-10) + cookie httpOnly. */
const defaultClient = createApiClient(undefined, createSessionFetch(), {
  credentials: 'include',
});

function assertTokens(data: AuthResponse | undefined, response: Response): AuthTokens {
  if (data === undefined || typeof data['access-token'] !== 'string' || data['access-token'] === '') {
    throw new AuthApiError({ code: 'Unknown', status: response.status });
  }
  return { accessToken: data['access-token'], expiresIn: data['expires-in'] };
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
  };
}

export const authApi: AuthApi = createAuthApi(defaultClient);
