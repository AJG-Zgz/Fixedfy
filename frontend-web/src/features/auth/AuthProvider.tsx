import { useEffect, useRef, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuthStore } from './auth-store';
import { subscribeSessionExpired } from './session-events';

interface AuthProviderProps {
  readonly children: ReactNode;
}

/**
 * Bootstrap de sesión (sin Context: el estado vive en Zustand).
 *
 * - Un ÚNICO refresh silencioso al arrancar. Si falla (sin cookie, caducada…)
 *   la app queda anónima sin romper el render; el guard de StrictMode evita
 *   repetir la llamada en el doble montaje de desarrollo.
 * - Escucha la expiración notificada por el middleware y navega a `/login`.
 */
export function AuthProvider({ children }: AuthProviderProps) {
  const navigate = useNavigate();
  const bootstrapped = useRef(false);

  useEffect(
    () =>
      subscribeSessionExpired(() => {
        useAuthStore.getState().clearSession();
        navigate('/login', { replace: true });
      }),
    [navigate],
  );

  useEffect(() => {
    if (bootstrapped.current) {
      return;
    }
    bootstrapped.current = true;
    if (useAuthStore.getState().status === 'anonymous') {
      void useAuthStore.getState().refresh();
    }
  }, []);

  return <>{children}</>;
}
