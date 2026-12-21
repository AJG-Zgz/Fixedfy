import { useQuery } from '@tanstack/react-query';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { useAuthStore } from '../../auth/auth-store';
import { usersApi } from '../../users/api/users-api';
import {
  useOperatorDenialStore,
  type IncidentCapabilities,
} from '../lib/incident-capabilities';

/**
 * Capacidades observables del caller (spec 007 §6) — patrón D-T5-1 de 005: el
 * JWT no expone rol (003 D5) y no hay `/me` con permisos, así que la UI sondea
 * `GET /users` (permiso `User:List`, exclusivo de TenantAdmin). Coste: una
 * lectura `pageSize: 1` cacheada bajo key propia del feature. Ver la
 * documentación de `lib/incident-capabilities.ts` para la presunción de
 * operador sobre Agent∪Reporter y el downgrade por 403 observado (puro UX: la
 * autoridad es el backend por petición — AGENTS §13/baseline).
 *
 * La key incluye `sessionId` (WB-01/BK-04, como el resto del feature): otra
 * sesión jamás rehidrata el sondeo ajeno y `AuthProvider` purga el caché al
 * cerrar la sesión; el store de denegación se ancla a la misma identidad.
 */
export const INCIDENT_PROBE_PAGE_SIZE = 1;

export function incidentProbeQueryKey(sessionId: string | null) {
  return ['incident-caps', 'admin-probe', sessionId] as const;
}

export function useIncidentCapabilities(enabled: boolean): IncidentCapabilities {
  const sessionId = useAuthStore((state) => state.sessionId);
  const denied = useOperatorDenialStore((state) =>
    state.sessionId === sessionId ? state.denied : false,
  );

  const probe = useQuery({
    queryKey: incidentProbeQueryKey(sessionId),
    queryFn: () =>
      usersApi.listUsers({ page: 1, pageSize: INCIDENT_PROBE_PAGE_SIZE }),
    enabled,
    staleTime: 60_000,
  });

  // 200 → TenantAdmin; 403 `Forbidden` → NO admin (Agent o Reporter); cualquier
  // otro resultado (pendiente, red, gate de contraseña) deja el render
  // fail-closed: sin acciones mutantes hasta que el backend responda claro.
  const probeError = probe.isError ? toAuthApiError(probe.error) : null;
  const isAdmin = probe.data !== undefined;
  const isNotAdmin = !isAdmin && probeError !== null && probeError.code === 'Forbidden';
  const settled = isAdmin || isNotAdmin;

  return {
    settled,
    isOrgAdmin: isAdmin,
    // Presunción de operador mientras no se observe lo contrario (ver el doc
    // del módulo de capacidades); con denegación registrada, vista Reporter.
    isOperator: settled && !denied,
    // El selector manual necesita el directorio de usuarios: SOLO Admin.
    canManualAssign: isAdmin && !denied,
  };
}
