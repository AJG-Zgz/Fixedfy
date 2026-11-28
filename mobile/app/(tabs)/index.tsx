import { HomeScreen } from '@/screens/home-screen';
import React from 'react';

/**
 * Ruta `/` (pantalla placeholder). La lógica de presentación vive en
 * `src/screens/home-screen` para poder testearla sin el runtime de rutas.
 */
export default function Index() {
  return <HomeScreen />;
}
