import { Navigate, Outlet } from 'react-router-dom';
import { useAuthStore } from './auth-store';

/**
 * Guard de ruta del gate transversal (spec 003 US-6/H6). Envuelve las rutas de
 * la app: si la sesión está autenticada y el cambio de contraseña sigue
 * pendiente, NAVEGAR A OTRO LADO ESTÁ BLOQUEADO — cualquier ruta hija redirige a
 * `/change-password` (el backend, además, deniega cada endpoint salvo
 * `me/change-password` y `auth/refresh|logout` con `403 PasswordChangeRequired`;
 * la UI es comodidad, nunca control de autorización).
 *
 * Tras el `204` de change-password, `completePasswordChange` libera el flag y
 * el `Outlet` renderiza la ruta solicitada.
 */
export function PasswordChangeGate() {
  const status = useAuthStore((state) => state.status);
  const passwordChangeRequired = useAuthStore((state) => state.passwordChangeRequired);

  if (status === 'authenticated' && passwordChangeRequired) {
    return <Navigate to="/change-password" replace />;
  }

  return <Outlet />;
}
