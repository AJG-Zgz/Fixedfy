import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import { authApiErrorFromResponse, toAuthApiError } from '../../auth/api/auth-errors';
import { sessionApiClient } from '../../auth/api/session-client';

/**
 * Capa API del directorio de usuarios (spec 003 US-5, tarea T7). Tipada sobre el
 * cliente generado (openapi-fetch + schema.ts): NUNCA `fetch` suelto (AGENTS §5).
 * Los errores del server se normalizan a `AuthApiError` (código estable +
 * status + Retry-After), sin PII: el email del input nunca se copia al error.
 */

type UserListItemResponse = components['schemas']['UserListItemResponse'];
type InviteUserResponse = components['schemas']['InviteUserResponse'];
type ManageUserResponse = components['schemas']['ManageUserResponse'];

/** Roles del contrato (VO `Role`, sensible a mayúsculas). */
export const USER_ROLES = ['TenantAdmin', 'Agent', 'Reporter'] as const;
export type UserRole = (typeof USER_ROLES)[number];

/** Estados de membership del contrato (minúsculas, §5). */
export const MEMBER_STATUSES = ['invited', 'active', 'deactivated'] as const;
export type MemberStatus = (typeof MEMBER_STATUSES)[number];

/** Valores de `status` aceptados por `PATCH /users/{id}`. */
export const MANAGE_STATUSES = ['active', 'deactivated'] as const;
export type ManageStatus = (typeof MANAGE_STATUSES)[number];

export function isUserRole(value: string): value is UserRole {
  return (USER_ROLES as readonly string[]).includes(value);
}

export type UserListItem = UserListItemResponse;

export interface UsersListFilters {
  readonly page: number;
  readonly pageSize: number;
  readonly status?: MemberStatus;
  readonly role?: UserRole;
}

export interface UsersPageResult {
  readonly items: readonly UserListItem[];
  /** Valor de la cabecera `X-Total-Count` (total sin paginar del contrato). */
  readonly totalCount: number;
}

export interface InviteUserInput {
  readonly email: string;
  readonly role: UserRole;
  readonly initialPassword: string;
}

/** PATCH parcial (H11): al menos un campo; la combinación se aplica atómicamente. */
export interface ManageUserPatch {
  readonly status?: ManageStatus;
  readonly role?: UserRole;
}

export interface UsersApi {
  readonly listUsers: (filters: UsersListFilters) => Promise<UsersPageResult>;
  readonly inviteUser: (input: InviteUserInput) => Promise<InviteUserResponse>;
  readonly manageUser: (userId: string, patch: ManageUserPatch) => Promise<ManageUserResponse>;
}

function parseTotalCount(response: Response, fallback: number): number {
  const raw = response.headers.get('X-Total-Count');
  if (raw === null) {
    return fallback;
  }
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : fallback;
}

/** Construye la API de usuarios sobre el cliente generado (inyectable en tests). */
export function createUsersApi(client: ApiClient): UsersApi {
  return {
    async listUsers(filters): Promise<UsersPageResult> {
      try {
        const { data, error, response } = await client.GET('/api/v1/users', {
          params: { query: { ...filters } },
        });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        const items = data ?? [];
        return { items, totalCount: parseTotalCount(response, items.length) };
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async inviteUser(input): Promise<InviteUserResponse> {
      try {
        const { data, error, response } = await client.POST('/api/v1/users', {
          body: {
            email: input.email,
            role: input.role,
            'initial-password': input.initialPassword,
          },
        });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        if (data === undefined) {
          throw authApiErrorFromResponse(undefined, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async manageUser(userId, patch): Promise<ManageUserResponse> {
      try {
        const { data, error, response } = await client.PATCH('/api/v1/users/{id}', {
          params: { path: { id: userId } },
          body: { ...patch },
        });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        if (data === undefined) {
          throw authApiErrorFromResponse(undefined, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

export const usersApi: UsersApi = createUsersApi(sessionApiClient);
