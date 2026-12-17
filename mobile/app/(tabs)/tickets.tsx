import { useRouter } from 'expo-router';
import React from 'react';

import { IncidentsListScreen } from '@/screens/incidents-list-screen';

/**
 * Ruta `/(tabs)/tickets` — pestaña de la lista (spec 006 §7, T6). Fina: solo
 * pone la navegación; la lógica vive en `src/screens/incidents-list-screen`
 * (patrón de 002: las pantallas no importan `expo-router` y se testean sin el
 * runtime de rutas).
 *
 * Navegación tipada mínima (hrefs del contrato de rutas; con codegen de typed
 * routes activado en `app.json`, el IDE estrecha pathname/params; sin él, el
 * fallback `Href = string | HrefObject` de expo-router también compila):
 * - fila → `/tickets/[id]` (push: atrás vuelve a la pestaña)
 * - crear → `/tickets/new` (modal declarado en `app/_layout.tsx`)
 */
export default function TicketsTab() {
  const router = useRouter();
  return (
    <IncidentsListScreen
      onOpenIncident={(incidentId) => {
        router.push({ pathname: '/tickets/[id]', params: { id: incidentId } });
      }}
      onCreateNew={() => {
        router.push({ pathname: '/tickets/new' });
      }}
    />
  );
}
