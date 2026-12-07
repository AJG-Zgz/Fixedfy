/**
 * Notificación de sesión expirada entre la capa HTTP y el router.
 *
 * El api-client no conoce `expo-router`; al fallar el refresh delega en el
 * puente de sesión, que limpia el store y llama aquí. El layout raíz se
 * suscribe y navega a `/login` (registro de listeners tipado y testeable).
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
