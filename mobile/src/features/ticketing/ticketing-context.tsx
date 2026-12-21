import {
  createContext,
  useCallback,
  useContext,
  useMemo,
  useState,
  type ReactNode,
} from 'react';

import { getAccessToken } from '@/features/auth/auth-service';
import { decodeAccessTokenClaims } from '@/features/auth/decode-access-token';
import { useSession } from '@/features/auth/session-context';

import { purgeAttachmentCache } from './attachment-transfer';
import { normalizeTicketingRole, type TicketingRole } from './incident-lifecycle';
import { TicketingQueryCache, type QueryKey } from './ticketing-cache';

/**
 * Composición del estado-server del feature ticketing (spec 006 §7, T6) en el
 * idioma de la app (patrón `SessionProvider` de 002/004: provider de contexto +
 * hook, cero librerías nuevas — ver `ticketing-cache.ts`).
 *
 * `sessionId` (AGENTS.md §15 / aislamiento de caché): identificador para las
 * keys `['incidents', sessionId, …]`. En la web T5 es un id efímero del
 * auth-store; el session-store móvil no lo tiene, así que se deriva del JWT ya
 * decodificado en el login: `userId` (claim `sub`), con fallback `tenantId` y,
 * si el token no decodifica claims (caso degenerado — el backend firma RS256
 * con ambos), el literal `'session'`. La autoridad del tenant es SIEMPRE el
 * JWT en servidor; esto solo acota la caché local.
 *
 * Ciclo de vida: la purga vive en el propio store externo
 * (`cache.syncSession`, guard idempotente invocado en render): al cambiar la
 * sesión purga todo y las suscripciones avisan a las pantallas montadas. Los
 * datos de una sesión anterior no se releen nunca: keys acotadas + purga.
 * MOB-001 (spec 017): esa misma transición arrastra además la purga de los
 * ficheros de adjuntos del dispositivo (`purgeAttachmentCache`), que no viven
 * en la caché de consultas sino en `Paths.cache`.
 */
export interface TicketingContextValue {
  /** Identificador de sesión para las keys de caché; `null` sin sesión. */
  readonly sessionId: string | null;
  /**
   * Rol efectivo del caller para GOBERNAR SOLO EL RENDER (matriz D2 de 007).
   * `null` = rol desconocido. LIMITACIÓN mÓVIL documentada (spec 007 §7 / informe
   * T6): el access token del backend 003 NO viaja claims de rol/permisos (solo
   * `sub`/`tenant_id`/`tenant_slug`/`jti`) y no hay endpoint `/me` de rol; la
   * única fuente de membresías (`GET /users`) está gateada por `User:List`
   * (admin), no accesible de forma fiable para un Agent. Por eso `role` se deriva
   * de forma defensiva de un claim `role` OPCIONAL (adelante-compatibilidad) y
   * hoy resuelve a `null` ⇒ la UI degrada al modo Agent-like en render y la
   * autorización REAL la impone siempre el backend (403 `TransitionForbidden`,
   * 403 genérico, 403 `InternalCommentForbidden`). La app jamás autoriza.
   */
  readonly role: TicketingRole | null;
  readonly cache: TicketingQueryCache;
  /** Invalida una entrada exacta o todo su prefijo (notifica a los hooks). */
  invalidate(prefix: QueryKey): void;
}

const TicketingContext = createContext<TicketingContextValue | null>(null);

/**
 * Derivación pura del `sessionId` (exportada para tests): `authenticated` +
 * access token vigente → `userId` (claim `sub`) ?? `tenantId` (claim
 * `tenant_id`) ?? `'session'` (token decodificable sin claims — degenerado).
 * `null` sin sesión o sin token. Ningún fragmento del JWT se expone: SOLO se
 * usan los dos ids de clave de caché.
 */
export function deriveTicketingSessionId(
  authenticated: boolean,
  token: string | null,
): string | null {
  if (!authenticated || token === null) {
    return null;
  }
  const claims = decodeAccessTokenClaims(token);
  return claims.userId ?? claims.tenantId ?? 'session';
}

/**
 * Lee un claim de rol OPCIONAL del payload del JWT SIN verificar firma/expiración
 * (dato de presentación, igual que `decodeAccessTokenClaims` de 004). Hoy el
 * backend no emite ese claim → `null` (ver `TicketingContextValue.role`). No se
 * expone ningún otro fragmento del token.
 */
function readRoleClaim(token: string): string | null {
  const payload = token.split('.')[1];
  if (payload === undefined || payload === '') {
    return null;
  }
  try {
    const base64 = payload.replace(/-/gu, '+').replace(/_/gu, '/');
    const padded = base64.padEnd(Math.ceil(base64.length / 4) * 4, '=');
    const data = JSON.parse(atob(padded)) as unknown;
    if (data === null || typeof data !== 'object') {
      return null;
    }
    const role = (data as Record<string, unknown>)['role'];
    return typeof role === 'string' ? role : null;
  } catch {
    return null;
  }
}

/**
 * Derivación pura del `role` (exportada para tests): sesión + claim `role`
 * reconocible → `TicketingRole`; en otro caso (sin sesión, sin claim, rol fuera
 * del catálogo) `null`. Fail-closed: nunca se infiere el rol más privilegiado.
 */
export function deriveTicketingRole(
  authenticated: boolean,
  token: string | null,
): TicketingRole | null {
  if (!authenticated || token === null) {
    return null;
  }
  return normalizeTicketingRole(readRoleClaim(token));
}

export function TicketingProvider({ children }: { readonly children: ReactNode }) {
  const { authenticated } = useSession();

  // Identidad estable por montaje (sin refs: `useState` perezoso es el patrón
  // admitido para instancias-lazy por el lint react-hooks de expo-config).
  const [cache] = useState(() => new TicketingQueryCache());

  const { sessionId, role } = useMemo<{ sessionId: string | null; role: TicketingRole | null }>(
    () => {
      const token = getAccessToken();
      return {
        sessionId: deriveTicketingSessionId(authenticated, token),
        role: deriveTicketingRole(authenticated, token),
      };
    },
    [authenticated],
  );

  // Purga en toda transición de sesión (cierre, expiración, cambio de usuario).
  // Voluntariamente NO es un efecto: los efectos de los hijos corren antes que
  // los del provider y borrarían cargas recién iniciadas. `syncSession` es un
  // guard idempotente del store externo (no-op mientras la sesión no cambia),
  // patrón admitido por React para cachés de módulos.
  //
  // MOB-001 (spec 017): cuando el guard detecta transición, la purga se
  // extiende a los FICHEROS de adjuntos en `Paths.cache`. No pueden quedarse
  // atrás: `TicketingQueryCache` solo borra entradas en memoria, y el contenido
  // binario lo escribe `attachment-transfer.ts` en disco (MASVS-STORAGE-1). Es
  // fuego-y-olvido y best-effort — `purgeAttachmentCache` nunca rechaza, así que
  // un fallo de disco no bloquea el cierre de sesión; el resto lo cubre el
  // barrido por namespace en la siguiente transición.
  if (cache.syncSession(sessionId)) {
    void purgeAttachmentCache();
  }

  const invalidate = useCallback(
    (prefix: QueryKey) => {
      cache.invalidatePrefix(prefix);
    },
    [cache],
  );

  const value = useMemo<TicketingContextValue>(
    () => ({ sessionId, role, cache, invalidate }),
    [sessionId, role, cache, invalidate],
  );

  return <TicketingContext.Provider value={value}>{children}</TicketingContext.Provider>;
}

export function useTicketing(): TicketingContextValue {
  const value = useContext(TicketingContext);
  if (value === null) {
    throw new Error('useTicketing debe usarse dentro de <TicketingProvider>');
  }
  return value;
}
