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
  completeTwoFactorSignIn,
  signIn as signInWithPassword,
  signOut as signOutSession,
} from './auth-service';
import { subscribeSessionExpired } from './session-events';
import type { LoginResult } from './auth-api';

export interface SessionCredentials {
  readonly email: string;
  readonly password: string;
}

export interface SessionContextValue {
  /** `false` mientras se intenta el refresh silencioso de arranque. */
  readonly ready: boolean;
  readonly authenticated: boolean;
  /**
   * Devuelve el resultado discriminado del login (spec 004 US-2): con 2FA
   * activado la UI debe abrir el challenge; `authenticated` SOLO cambia en la
   * rama `session`.
   */
  signIn(credentials: SessionCredentials): Promise<LoginResult>;
  /**
   * Segundo paso del login 2FA: canjea el desafío (en memoria de la UI) por la
   * sesión completa y marca autenticación. Los fallos no alteran la sesión.
   */
  completeTwoFactor(twoFactorToken: string, code: string): Promise<void>;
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
    const result = await signInWithPassword(credentials);
    // Con 2FA (spec 004 US-2) NO hay sesión todavía: el gate no debe mover.
    if (result.kind === 'session') {
      setAuthenticated(true);
    }
    return result;
  }, []);

  const completeTwoFactor = useCallback(async (twoFactorToken: string, code: string) => {
    await completeTwoFactorSignIn(twoFactorToken, code);
    setAuthenticated(true);
  }, []);

  const signOut = useCallback(async (allDevices?: boolean) => {
    await signOutSession(allDevices);
    setAuthenticated(false);
  }, []);

  const value = useMemo<SessionContextValue>(
    () => ({ ready, authenticated, signIn, completeTwoFactor, signOut }),
    [ready, authenticated, signIn, completeTwoFactor, signOut],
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

/**
 * Versión no lanzante de `useSession`: devuelve `null` fuera del provider. La
 * usan las composiciones por defecto de las pantallas (p. ej. el verify 2FA de
 * `LoginScreen`) para aprovechar el estado de `SessionProvider` cuando existe
 * y seguir siendo renderizables/testeables sin él.
 */
export function useOptionalSession(): SessionContextValue | null {
  return useContext(SessionContext);
}
