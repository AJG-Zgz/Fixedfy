import { useLocalSearchParams, useRouter } from 'expo-router';
import React from 'react';

import { IncidentDetailScreen } from '@/screens/incident-detail-screen';

/**
 * Ruta `/tickets/[id]` — detalle (spec 006 US-3, T6). Fina: normaliza los
 * params de expo-router (`string | string[] | undefined`) a valores planos —
 * un `id` de forma inválida queda vacío y la pantalla degrada al 404 uniforme
 * del contrato sin reintentar la red (patrón defensivo de 004 con params de
 * ruta). `created=1` (puesto solo por `/tickets/new` tras el 201) activa el
 * aviso de éxito desechable; cualquier otro valor se ignora.
 */
function firstParam(value: string | string[] | undefined): string {
  if (typeof value === 'string') {
    return value;
  }
  if (Array.isArray(value)) {
    return value[0] ?? '';
  }
  return '';
}

export default function TicketDetailRoute() {
  const router = useRouter();
  const params = useLocalSearchParams();
  const incidentId = firstParam(params['id']);
  const justCreated = firstParam(params['created']) === '1';
  return (
    <IncidentDetailScreen
      incidentId={incidentId}
      justCreated={justCreated}
      onBack={() => {
        router.back();
      }}
    />
  );
}
