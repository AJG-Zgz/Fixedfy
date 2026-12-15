import { Navigate, Outlet, useLocation } from 'react-router-dom';
import { useAuthStore } from './auth-store';

/**
 * Ruta destino del gate de 2FA (spec 004 US-3): el `TwoFactorGate` la EXCEPTÚA
 * del redirect para no bloquearse a sí misma (su destino vive dentro del shell,
 * a diferencia de `/change-password` que es hermano del guard de 003).
 */
export const TWO_FACTOR_SETTINGS_PATH = '/settings/security';

/**
 * Guard de ruta del gate transversal de 2FA (espejo de `PasswordChangeGate`,
 * spec 003 H6; US-3 de 004). Si la sesión está autenticada y el backend afirmó
 * `403 TwoFactorRequired` (admin activo sin 2FA, resuelto por BD por petición),
 * CUALQUIER ruta hija redirige a `/settings/security` — navegación bloqueada
 * mientras persista el flag (lo libera `completeTwoFactorSetup` tras activar).
 *
 * La UI es comodidad, nunca control de autorización: la autoridad emite el 403
 * en cada endpoint no exento (matriz S-01). `/login/2fa` y `/login` viven fuera
 * de este guard (rutas de sesión), igual que `/change-password` del gate 003.
 */
export function TwoFactorGate() {
  const status = useAuthStore((state) => state.status);
  const twoFactorRequired = useAuthStore((state) => state.twoFactorRequired);
  const location = useLocation();

  if (
    status === 'authenticated' &&
    twoFactorRequired &&
    location.pathname !== TWO_FACTOR_SETTINGS_PATH
  ) {
    return <Navigate to={TWO_FACTOR_SETTINGS_PATH} replace />;
  }

  return <Outlet />;
}
