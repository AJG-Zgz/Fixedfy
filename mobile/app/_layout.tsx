import { Stack } from 'expo-router';
import { StatusBar } from 'expo-status-bar';
import React from 'react';

import '@/i18n';
import { SessionGate } from '@/features/auth/session-gate';
import { SessionProvider } from '@/features/auth/session-context';
import { TicketingProvider } from '@/features/ticketing/ticketing-context';

/**
 * Layout raíz (spec 001 T8.1 + spec 002 T6.3 + spec 006 T6): shell + i18n +
 * sesión + caché del feature ticketing.
 *
 * `SessionProvider` intenta un refresh silencioso al arrancar; `SessionGate`
 * redirige a `/login` sin sesión y a `/(tabs)` con sesión. La expiración de
 * sesión la notifica el puente del api-client (sin acoplar el cliente al
 * router). `TicketingProvider` vive bajo `SessionProvider`: deriva el
 * `sessionId` de las claims del JWT y purga la caché del feature en toda
 * transición de sesión (AGENTS.md §15).
 */
export default function RootLayout() {
  return (
    <SessionProvider>
      <TicketingProvider>
        <StatusBar style="auto" />
        <SessionGate>
          <Stack>
            <Stack.Screen name="(tabs)" options={{ headerShown: false }} />
            <Stack.Screen name="login" options={{ headerShown: false }} />
            {/* Alta como modal (spec 006 §7; decisión de navegación documentada
                en `src/screens/incident-create-screen.tsx`). */}
            <Stack.Screen name="tickets/new" options={{ presentation: 'modal' }} />
            <Stack.Screen name="tickets/[id]" />
          </Stack>
        </SessionGate>
      </TicketingProvider>
    </SessionProvider>
  );
}
