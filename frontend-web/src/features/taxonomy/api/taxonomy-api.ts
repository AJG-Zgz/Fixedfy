import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import { authApiErrorFromResponse, toAuthApiError } from '../../auth/api/auth-errors';
import { sessionApiClient } from '../../auth/api/session-client';

/**
 * Capa API de la taxonomía (spec 005 US-2…US-4, tarea T5). Tipada sobre el
 * cliente generado desde el contrato de T4 (`/api/v1/categories`,
 * `/api/v1/priorities`): NUNCA `fetch` suelto (AGENTS §5). El cuerpo del
 * contrato es kebab-case (`is-active`, `sort-order`, `created-at`) — igual que
 * el contrato de 003 verificado en runtime por la batería de integración.
 *
 * Sin paginación: las listas del tenant están acotadas por la regla de dominio
 * (≤200 entradas por tipo) y llegan ORDENADAS por el backend (categorías por
 * `NameKey`; prioridades por `sort-order` y luego nombre). La UI no reordena.
 *
 * Los errores ProblemDetails del server se normalizan a `AuthApiError` (código
 * estable + status) y se traducen por `taxonomyErrorKey` (spec §7). La taxonomía
 * no contiene PII (spec §9); ningún campo del input se copia al error.
 */

type CategoryResponse = components['schemas']['CategoryResponse'];
type PriorityResponse = components['schemas']['PriorityResponse'];

export type CategoryEntry = CategoryResponse;
export type PriorityEntry = PriorityResponse;

/** Los dos recursos de la taxonomía (`kind` discrimina UI, validación y keys). */
export const TAXONOMY_KINDS = ['category', 'priority'] as const;
export type TaxonomyKind = (typeof TAXONOMY_KINDS)[number];

/** `POST /categories`: description `null` = sin descripción (el VO lo admite). */
export interface CreateCategoryInput {
  readonly name: string;
  readonly description: string | null;
}

/** `POST /priorities`: sort-order 1..100 (VO `SortOrder`; spec 005 §3 reg. 4). */
export interface CreatePriorityInput {
  readonly name: string;
  readonly sortOrder: number;
}

/**
 * `PATCH /{id}` parcial (spec US-4; decisión T2: en el cable `null` = campo NO
 * presente y `description: ""` = LIMPIAR). Por eso `undefined` aquí significa
 * "ausente" (no se serializa el campo) y `""` se envía tal cual para borrar la
 * descripción: nunca se manda `null` de PATCH desde la UI. `isActive` es la
 * única "eliminación" posible (D2: no existe borrado físico).
 */
export interface UpdateCategoryPatch {
  readonly name?: string;
  readonly description?: string;
  readonly isActive?: boolean;
}

export interface UpdatePriorityPatch {
  readonly name?: string;
  readonly sortOrder?: number;
  readonly isActive?: boolean;
}

export interface TaxonomyApi {
  readonly listCategories: () => Promise<readonly CategoryEntry[]>;
  readonly createCategory: (input: CreateCategoryInput) => Promise<CategoryEntry>;
  readonly updateCategory: (id: string, patch: UpdateCategoryPatch) => Promise<CategoryEntry>;
  readonly listPriorities: () => Promise<readonly PriorityEntry[]>;
  readonly createPriority: (input: CreatePriorityInput) => Promise<PriorityEntry>;
  readonly updatePriority: (id: string, patch: UpdatePriorityPatch) => Promise<PriorityEntry>;
}

/** Solo los campos presentes del PATCH (null/undefined = ausente, D2 de 005). */
function toCategoryPatchBody(patch: UpdateCategoryPatch): components['schemas']['UpdateCategoryRequest'] {
  return {
    ...(patch.name === undefined ? {} : { name: patch.name }),
    ...(patch.description === undefined ? {} : { description: patch.description }),
    ...(patch.isActive === undefined ? {} : { 'is-active': patch.isActive }),
  };
}

function toPriorityPatchBody(patch: UpdatePriorityPatch): components['schemas']['UpdatePriorityRequest'] {
  return {
    ...(patch.name === undefined ? {} : { name: patch.name }),
    ...(patch.sortOrder === undefined ? {} : { 'sort-order': patch.sortOrder }),
    ...(patch.isActive === undefined ? {} : { 'is-active': patch.isActive }),
  };
}

/** Construye la API de taxonomía sobre el cliente generado (inyectable en tests). */
export function createTaxonomyApi(client: ApiClient): TaxonomyApi {
  return {
    async listCategories(): Promise<readonly CategoryEntry[]> {
      try {
        const { data, error, response } = await client.GET('/api/v1/categories');
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        return data ?? [];
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async createCategory(input): Promise<CategoryEntry> {
      try {
        const { data, error, response } = await client.POST('/api/v1/categories', {
          body: { name: input.name, description: input.description },
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async updateCategory(id, patch): Promise<CategoryEntry> {
      try {
        const { data, error, response } = await client.PATCH('/api/v1/categories/{id}', {
          params: { path: { id } },
          body: toCategoryPatchBody(patch),
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async listPriorities(): Promise<readonly PriorityEntry[]> {
      try {
        const { data, error, response } = await client.GET('/api/v1/priorities');
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        return data ?? [];
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async createPriority(input): Promise<PriorityEntry> {
      try {
        const { data, error, response } = await client.POST('/api/v1/priorities', {
          body: { name: input.name, 'sort-order': input.sortOrder },
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async updatePriority(id, patch): Promise<PriorityEntry> {
      try {
        const { data, error, response } = await client.PATCH('/api/v1/priorities/{id}', {
          params: { path: { id } },
          body: toPriorityPatchBody(patch),
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

// Instancia por defecto sobre el cliente de sesión compartido (única instancia,
// anti refresh concurrente; mismo patrón que users-api/privacy-api).
export const taxonomyApi: TaxonomyApi = createTaxonomyApi(sessionApiClient);
