import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, type ReactNode } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuthStore } from './auth-store';
import {
  subscribePasswordChangeRequired,
  subscribeSessionEnded,
  subscribeSessionExpired,
  subscribeTwoFactorRequired,
} from './session-events';
import { TWO_FACTOR_SETTINGS_PATH } from './TwoFactorGate';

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
 * - Escucha el gate H6/US-6 (middleware detectó `403 PasswordChangeRequired`)
 *   y navega a `/change-password`; el `PasswordChangeGate` bloquea desde allí
 *   el resto de la app hasta completar el cambio.
 * - WB-01/BK-04: purga el caché de React Query cuando la sesión termina (logout
 *   explícito o expiración). El caché guarda PII del directorio (emails, roles,
 *   estados); dejarlo vivo tras cerrar sesión permitiría que otra sesión lo
 *   rehidrase (o se filtre en capturas/depuración). El `QueryClient` se obtiene
 *   con `useQueryClient()` porque `App` monta este provider DENTRO del
 *   `QueryClientProvider`, así que el purgado ocurre sobre la misma instancia
 *   que usan las queries del negocio.
 */
export function AuthProvider({ children }: AuthProviderProps) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const bootstrapped = useRef(false);

  useEffect(
    () =>
      subscribeSessionExpired(() => {
        queryClient.clear();
        useAuthStore.getState().clearSession();
        navigate('/login', { replace: true });
      }),
    [navigate, queryClient],
  );

  useEffect(
    () =>
      subscribeSessionEnded(() => {
        queryClient.clear();
      }),
    [queryClient],
  );

  useEffect(
    () =>
      subscribePasswordChangeRequired(() => {
        navigate('/change-password', { replace: true });
      }),
    [navigate],
  );

  // Gate US-3 (spec 004): el middleware detectó `403 TwoFactorRequired`. Espejo
  // del anterior: la navegación vive aquí (el middleware no conoce el router) y
  // `TwoFactorGate` mantiene el bloqueo hasta completar la activación.
  useEffect(
    () =>
      subscribeTwoFactorRequired(() => {
        navigate(TWO_FACTOR_SETTINGS_PATH, { replace: true });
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
