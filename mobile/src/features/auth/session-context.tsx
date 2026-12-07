import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';

import {
  bootstrapSession,
  signIn as signInWithPassword,
  signOut as signOutSession,
} from './auth-service';
import { subscribeSessionExpired } from './session-events';

export interface SessionCredentials {
  readonly email: string;
  readonly password: string;
}

export interface SessionContextValue {
  /** `false` mientras se intenta el refresh silencioso de arranque. */
  readonly ready: boolean;
  readonly authenticated: boolean;
  signIn(credentials: SessionCredentials): Promise<void>;
  signOut(allDevices?: boolean): Promise<void>;
}

const SessionContext = createContext<SessionContextValue | null>(null);

/**
 * Provider de sesión de la app móvil (spec 002 T6.3).
 *
 * - Un ÚNICO refresh silencioso al arrancar (single-flight en el store). Si no
 *   hay cookie, la app queda anónima sin romper el render.
 * - Se suscribe a la expiración notificada por el puente del api-client: limpia
 *   el estado y deja que el `SessionGate` navegue a `/login`.
 */
export function SessionProvider({ children }: { readonly children: ReactNode }) {
  const [ready, setReady] = useState(false);
  const [authenticated, setAuthenticated] = useState(false);
  const bootstrapped = useRef(false);

  useEffect(() => {
    const unsubscribe = subscribeSessionExpired(() => {
      setAuthenticated(false);
    });

    if (!bootstrapped.current) {
      bootstrapped.current = true;
      void bootstrapSession()
        .then((restored) => {
          setAuthenticated(restored);
        })
        .finally(() => {
          setReady(true);
        });
    }

    return unsubscribe;
  }, []);

  const signIn = useCallback(async (credentials: SessionCredentials) => {
    await signInWithPassword(credentials);
    setAuthenticated(true);
  }, []);

  const signOut = useCallback(async (allDevices?: boolean) => {
    await signOutSession(allDevices);
    setAuthenticated(false);
  }, []);

  const value = useMemo<SessionContextValue>(
    () => ({ ready, authenticated, signIn, signOut }),
    [ready, authenticated, signIn, signOut],
  );

  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession(): SessionContextValue {
  const value = useContext(SessionContext);
  if (value === null) {
    throw new Error('useSession debe usarse dentro de <SessionProvider>');
  }
  return value;
}
