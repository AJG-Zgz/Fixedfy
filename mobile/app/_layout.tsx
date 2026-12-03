import { Stack } from 'expo-router';
import { StatusBar } from 'expo-status-bar';
import React from 'react';

import '@/i18n';
import { SessionGate } from '@/features/auth/session-gate';
import { SessionProvider } from '@/features/auth/session-context';

/**
 * Layout raíz (spec 001 T8.1 + spec 002 T6.3): shell + i18n + sesión.
 *
 * `SessionProvider` intenta un refresh silencioso al arrancar; `SessionGate`
 * redirige a `/login` sin sesión y a `/(tabs)` con sesión. La expiración de
 * sesión la notifica el puente del api-client (sin acoplar el cliente al router).
 */
export default function RootLayout() {
  return (
    <SessionProvider>
      <StatusBar style="auto" />
      <SessionGate>
        <Stack>
          <Stack.Screen name="(tabs)" options={{ headerShown: false }} />
          <Stack.Screen name="login" options={{ headerShown: false }} />
        </Stack>
      </SessionGate>
    </SessionProvider>
  );
}
