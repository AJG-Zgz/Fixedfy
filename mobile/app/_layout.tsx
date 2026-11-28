import { Stack } from 'expo-router';
import { StatusBar } from 'expo-status-bar';
import React from 'react';

import '@/i18n';

/**
 * Layout raíz (spec 001 T8.1): solo shell + i18n.
 * Providers de auth/query offline-first llegan con sus specs (002+).
 */
export default function RootLayout() {
  return (
    <>
      <StatusBar style="auto" />
      <Stack>
        <Stack.Screen name="(tabs)" options={{ headerShown: false }} />
      </Stack>
    </>
  );
}
