/**
 * Notificación de eventos de sesión entre la capa de estado y el router.
 *
 * El middleware no conoce react-router; el provider se suscribe y navega. Se usa
 * un registro de listeners (no un evento DOM) para mantener el flujo tipado y
 * testeable sin acoplarse a `window`.
 */
type SessionListener = () => void;

const expiredListeners = new Set<SessionListener>();
const passwordChangeListeners = new Set<SessionListener>();
const endedListeners = new Set<SessionListener>();

export function subscribeSessionExpired(listener: SessionListener): () => void {
  expiredListeners.add(listener);
  return () => {
    expiredListeners.delete(listener);
  };
}

export function notifySessionExpired(): void {
  for (const listener of [...expiredListeners]) {
    listener();
  }
}

/**
 * La sesión local terminó (logout explícito o expiración). Diferente de
 * `session-expired` (que además implica redirigir a `/login`): este evento solo
 * indica que YA no hay identidad de usuario asociada a esta pestaña, de modo que
 * cualquier dato de servidor cacheado (PII del directorio, roles, estados) debe
 * descartarse. Lo consume `AuthProvider` para purgar el caché de React Query.
 */
export function subscribeSessionEnded(listener: SessionListener): () => void {
  endedListeners.add(listener);
  return () => {
    endedListeners.delete(listener);
  };
}

export function notifySessionEnded(): void {
  for (const listener of [...endedListeners]) {
    listener();
  }
}

/**
 * Gate H6/US-6: el middleware detectó un `403 PasswordChangeRequired` en una
 * petición autenticada. El provider navega a `/change-password` y bloquea el
 * resto de la app hasta completar el cambio.
 */
export function subscribePasswordChangeRequired(listener: SessionListener): () => void {
  passwordChangeListeners.add(listener);
  return () => {
    passwordChangeListeners.delete(listener);
  };
}

export function notifyPasswordChangeRequired(): void {
  for (const listener of [...passwordChangeListeners]) {
    listener();
  }
}

const twoFactorListeners = new Set<SessionListener>();

/**
 * Gate US-3 (spec 004): el middleware detectó un `403 TwoFactorRequired` en una
 * petición autenticada (admin activo sin 2FA). El provider navega a
 * `/settings/security` y `TwoFactorGate` bloquea el resto de la app hasta
 * activar el segundo factor (espejo exacto del gate de contraseña).
 */
export function subscribeTwoFactorRequired(listener: SessionListener): () => void {
  twoFactorListeners.add(listener);
  return () => {
    twoFactorListeners.delete(listener);
  };
}

export function notifyTwoFactorRequired(): void {
  for (const listener of [...twoFactorListeners]) {
    listener();
  }
}
