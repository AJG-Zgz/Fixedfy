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
 */
export interface TicketingContextValue {
  /** Identificador de sesión para las keys de caché; `null` sin sesión. */
  readonly sessionId: string | null;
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

export function TicketingProvider({ children }: { readonly children: ReactNode }) {
  const { authenticated } = useSession();

  // Identidad estable por montaje (sin refs: `useState` perezoso es el patrón
  // admitido para instancias-lazy por el lint react-hooks de expo-config).
  const [cache] = useState(() => new TicketingQueryCache());

  const sessionId = useMemo<string | null>(
    () => deriveTicketingSessionId(authenticated, getAccessToken()),
    [authenticated],
  );

  // Purga en toda transición de sesión (cierre, expiración, cambio de usuario).
  // Voluntariamente NO es un efecto: los efectos de los hijos corren antes que
  // los del provider y borrarían cargas recién iniciadas. `syncSession` es un
  // guard idempotente del store externo (no-op mientras la sesión no cambia),
  // patrón admitido por React para cachés de módulos.
  cache.syncSession(sessionId);

  const invalidate = useCallback(
    (prefix: QueryKey) => {
      cache.invalidatePrefix(prefix);
    },
    [cache],
  );

  const value = useMemo<TicketingContextValue>(
    () => ({ sessionId, cache, invalidate }),
    [sessionId, cache, invalidate],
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
