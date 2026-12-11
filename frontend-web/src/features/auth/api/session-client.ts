import { createApiClient } from '../../../api-client';
import { createSessionFetch } from './auth-middleware';

/**
 * Cliente HTTP de sesión COMPARTIDO por todas las rutas autenticadas (spec 003,
 * T7). Existe un único instancia a propósito:
 *
 * - `createSessionFetch()` mantiene el estado single-flight del refresh; varias
 *   instancias provocarían REFRESH CONCURRENTES de la cookie httpOnly rotativa
 *   (spec 002: la reutilización de un refresh caducado se detecta como
 *   `TokenReused` y cierra la sesión).
 * - `credentials: 'include'` es necesario para que la cookie `refreshToken`
 *   viaje en login/refresh y en cualquier petición autenticada (mismo origen o
 *   proxy que rutea al backend).
 *
 * Las feature api (`auth-api`, `users-api`) reciben este cliente por defecto y
 * aceptan un cliente inyectable en sus fábricas `create*Api` para tests.
 */
export const sessionApiClient = createApiClient(undefined, createSessionFetch(), {
  credentials: 'include',
});
