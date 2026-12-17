import { useRouter } from 'expo-router';
import React from 'react';

import { IncidentCreateScreen } from '@/screens/incident-create-screen';

/**
 * Ruta `/tickets/new` — modal de alta (spec 006 US-1, T6; declarado con
 * `presentation: 'modal'` en `app/_layout.tsx`). Post-creación (decisión
 * ratificada de web T5, replicada): con id resuelto del 201 (cuerpo o
 * `Location`) se hace `router.replace` al detalle con `created=1` — el modal
 * desaparece del back-stack y «atrás» lleva a la lista; sin id, se vuelve a la
 * lista (ya invalidada por el hook: la alta aparece arriba, orden DESC).
 */
export default function NewTicketRoute() {
  const router = useRouter();
  return (
    <IncidentCreateScreen
      onCancel={() => {
        router.back();
      }}
      onCreated={(incidentId) => {
        if (incidentId !== '') {
          router.replace({
            pathname: '/tickets/[id]',
            params: { id: incidentId, created: '1' },
          });
        } else {
          router.back();
        }
      }}
    />
  );
}
