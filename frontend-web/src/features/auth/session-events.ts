/**
 * Notificación de sesión expirada entre la capa de estado y el router.
 *
 * El middleware no conoce react-router; el provider se suscribe y navega a
 * `/login`. Se usa un registro de listeners (no un evento DOM) para mantener el
 * flujo tipado y testeable sin acoplarse a `window`.
 */
type SessionExpiredListener = () => void;

const listeners = new Set<SessionExpiredListener>();

export function subscribeSessionExpired(listener: SessionExpiredListener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function notifySessionExpired(): void {
  for (const listener of [...listeners]) {
    listener();
  }
}
