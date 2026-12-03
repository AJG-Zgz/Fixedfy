/** Claims mínimos que consume la app (el backend firma RS256). */
export interface AccessTokenClaims {
  /** Claim `sub` (UserId). */
  readonly userId: string | null;
  /** Claim `tenant_id` (OrganizationId derivado en el backend). */
  readonly tenantId: string | null;
}

const EMPTY_CLAIMS: AccessTokenClaims = { userId: null, tenantId: null };

function decodeBase64UrlJson(segment: string): unknown {
  const base64 = segment.replace(/-/gu, '+').replace(/_/gu, '/');
  const padded = base64.padEnd(Math.ceil(base64.length / 4) * 4, '=');
  return JSON.parse(atob(padded)) as unknown;
}

/**
 * Decodifica el payload de un JWT para poblar `userId`/`tenantId` de la sesión.
 *
 * NO valida la firma ni la expiración: eso es responsabilidad del backend. Se
 * usa solo como dato de presentación/tenant de cliente; la autoridad sigue
 * siendo el token verificado en servidor. Cualquier token malformado degrada a
 * `{ userId: null, tenantId: null }` sin lanzar.
 */
export function decodeAccessTokenClaims(token: string): AccessTokenClaims {
  const payload = token.split('.')[1];
  if (payload === undefined || payload === '') {
    return EMPTY_CLAIMS;
  }
  try {
    const data = decodeBase64UrlJson(payload);
    if (data === null || typeof data !== 'object') {
      return EMPTY_CLAIMS;
    }
    const record = data as Record<string, unknown>;
    const sub = record['sub'];
    const tenant = record['tenant_id'];
    return {
      userId: typeof sub === 'string' && sub !== '' ? sub : null,
      tenantId: typeof tenant === 'string' && tenant !== '' ? tenant : null,
    };
  } catch {
    return EMPTY_CLAIMS;
  }
}
