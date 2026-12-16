import { type ApiClient } from '../../../../api-client';
import type { components } from '../../../../api-client/schema';
import { AuthApiError, authApiErrorFromResponse, toAuthApiError } from '../../api/auth-errors';
import { sessionApiClient } from '../../api/session-client';

/**
 * Capa API de la gestión de 2FA propia (spec 004 US-1/US-4/US-5, `me/2fa/*`).
 * Tipada sobre el cliente generado (sin `fetch` suelto, AGENTS §5); identidad
 * SOLO del access token (self-service estricto de BE-04, ningún id en el cuerpo).
 * Los errores ProblemDetails se normalizan a `AuthApiError` (código estable +
 * `Retry-After`) y se traducen por `twoFactorErrorKey` en la UI.
 *
 * Valores sensibles que esta capa maneja —`secret`, `otpauth-uri` y
 * `recovery-codes`—: se entregan UNA sola vez (contrato) y la UI los conserva
 * SOLO en memoria del componente mientras se muestran; nunca Web Storage, ni
 * query keys de React Query, ni logs.
 */

type RecoveryCodesResponse = components['schemas']['RecoveryCodesResponse'];
type TwoFactorCodeRequest = components['schemas']['TwoFactorCodeRequest'];
type TwoFactorDisableRequest = components['schemas']['TwoFactorDisableRequest'];

/** Secreto Base32 + URI otpauth para el QR (de una sola vista, H-14). */
export interface TwoFactorSetupResult {
  readonly secret: string;
  readonly otpauthUri: string;
}

export interface RecoveryCodesResult {
  readonly recoveryCodes: readonly string[];
}

export interface TwoFactorApi {
  /** `POST me/2fa/setup` → `{secret, otpauth-uri}` (409 `TwoFactorAlreadyEnabled`). */
  readonly setup: () => Promise<TwoFactorSetupResult>;
  /** `POST me/2fa/activate {code}` → 10 códigos de recuperación (409 `TwoFactorNotPending`). */
  readonly activate: (code: string) => Promise<RecoveryCodesResult>;
  /** `POST me/2fa/recovery-codes/regenerate {code}` → bloque nuevo (409 `TwoFactorNotEnabled`). */
  readonly regenerateRecoveryCodes: (code: string) => Promise<RecoveryCodesResult>;
  /** `POST me/2fa/disable {password, code}` → 204 (409 `TwoFactorMandatory` en admin). */
  readonly disable: (password: string, code: string) => Promise<void>;
}

function parseRecoveryCodes(data: RecoveryCodesResponse | undefined): RecoveryCodesResult {
  const codes: unknown = data?.['recovery-codes'];
  if (!Array.isArray(codes) || codes.some((code) => typeof code !== 'string')) {
    // Respuesta 200 corrupta (proxy): `Unknown` traducible, nunca códigos fantasma.
    throw new AuthApiError({ code: 'Unknown', status: 200 });
  }
  return { recoveryCodes: codes as readonly string[] };
}

/** Construye la API de 2FA sobre el cliente generado (inyectable en tests). */
export function createTwoFactorApi(client: ApiClient): TwoFactorApi {
  return {
    async setup(): Promise<TwoFactorSetupResult> {
      try {
        const { data, error, response } = await client.POST('/api/v1/me/2fa/setup');
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        return { secret: data.secret, otpauthUri: data['otpauth-uri'] };
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async activate(code: string): Promise<RecoveryCodesResult> {
      try {
        const body: TwoFactorCodeRequest = { code };
        const { data, error, response } = await client.POST('/api/v1/me/2fa/activate', { body });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        return parseRecoveryCodes(data);
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async regenerateRecoveryCodes(code: string): Promise<RecoveryCodesResult> {
      try {
        const body: TwoFactorCodeRequest = { code };
        const { data, error, response } = await client.POST(
          '/api/v1/me/2fa/recovery-codes/regenerate',
          { body },
        );
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        return parseRecoveryCodes(data);
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async disable(password: string, code: string): Promise<void> {
      try {
        const body: TwoFactorDisableRequest = { password, code };
        const { error, response } = await client.POST('/api/v1/me/2fa/disable', { body });
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

export const twoFactorApi: TwoFactorApi = createTwoFactorApi(sessionApiClient);
