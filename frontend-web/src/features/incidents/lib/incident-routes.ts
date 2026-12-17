/**
 * Rutas del feature (spec 006 §6): única fuente de verdad para la navegación
 * interna de incidents (tabla → detalle, crear → detalle). `App.tsx` monta
 * exactamente estas tres rutas dentro del shell autenticado.
 */

export const INCIDENTS_LIST_PATH = '/incidents' as const;
export const INCIDENTS_CREATE_PATH = '/incidents/new' as const;

export function incidentDetailPath(id: string): string {
  return `/incidents/${encodeURIComponent(id)}`;
}
