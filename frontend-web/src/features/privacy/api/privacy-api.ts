import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import { authApiErrorFromResponse, toAuthApiError } from '../../auth/api/auth-errors';
import { sessionApiClient } from '../../auth/api/session-client';
import { EXPORT_FALLBACK_FILENAME, filenameFromContentDisposition } from '../lib/download';

/**
 * Capa API de privacidad RGPD (spec 004 US-7, contrato BE-04): `GET me/export`
 * y `DELETE /me`. Tipada sobre el cliente generado (sin `fetch` suelto, AGENTS
 * §5) e identidad SOLO del access token (self-service estricto: ningún id en
 * URL ni cuerpo). El `sessionApiClient` comparte el middleware de sesión
 * (`credentials: 'include'`, refresh single-flight) y sus exenciones ya
 * declaradas para estas dos rutas (matriz S-01: exentas solo del gate 2FA).
 *
 * Errores ProblemDetails normalizados a `AuthApiError` (código estable +
 * `Retry-After`) y traducidos por `privacyExportErrorKey`/`privacyDeleteErrorKey`.
 */

type TwoFactorDisableRequest = components['schemas']['TwoFactorDisableRequest'];

/** Blob de la exportación + nombre de fichero (cabecera o fallback documentado). */
export interface PrivacyExportResult {
  readonly blob: Blob;
  readonly filename: string;
}

export interface PrivacyApi {
  /**
   * `GET me/export` → 200 adjunto JSON (`Content-Disposition: attachment;
   * filename=fixedfy-data-YYYYMMDD.json`). Se pide `parseAs: 'blob'`: el
   * contenido (perfil, 2FA, memberships, sesiones, auditoría) NO se interpreta
   * en el cliente, solo se descarga (H-14: la PII no entra en estado alguno).
   * 401 / 429 + `Retry-After` (5/h) se traducen a `AuthApiError`.
   */
  readonly exportData: () => Promise<PrivacyExportResult>;
  /**
   * `DELETE /me {password, code?}` → 204 cuenta eliminada. `code` se OMITE
   * cuando viene vacío (cuenta sin 2FA); con 2FA activo el backend lo exige y
   * responde 400 `TwoFactorCodeInvalid`. Otros: 401 `InvalidCredentials`,
   * 422 `LastActiveAdmin`, 429 + `Retry-After` (3/h).
   */
  readonly deleteAccount: (password: string, code: string | null) => Promise<void>;
}

/** Construye la API de privacidad sobre el cliente generado (inyectable en tests). */
export function createPrivacyApi(client: ApiClient): PrivacyApi {
  return {
    async exportData(): Promise<PrivacyExportResult> {
      try {
        const { data, error, response } = await client.GET('/api/v1/me/export', {
          parseAs: 'blob',
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        // Cabecera no confiable: sanea el nombre (basename, sin control chars)
        // y fallback fijo si falta.
        const filename =
          filenameFromContentDisposition(response.headers.get('Content-Disposition')) ??
          EXPORT_FALLBACK_FILENAME;
        return { blob: data, filename };
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async deleteAccount(password: string, code: string | null): Promise<void> {
      try {
        const body: TwoFactorDisableRequest = {
          password,
          ...(code === null || code === '' ? {} : { code }),
        };
        const { error, response } = await client.DELETE('/api/v1/me', { body });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

// Instancia por defecto sobre el cliente de sesión compartido (única, anti
// refresh concurrente; ver `session-client`).
export const privacyApi: PrivacyApi = createPrivacyApi(sessionApiClient);
