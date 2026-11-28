/**
 * T8.1 — render de la pantalla placeholder "Fixedfy" en ES y EN.
 * RTL 14: `render` es asíncrono; se esperan los queries del resultado.
 */
import { act, render, screen } from '@testing-library/react-native';
import React from 'react';

import { HomeScreen } from '@/screens/home-screen';
import { i18n } from '@/i18n';

describe('HomeScreen (placeholder spec 001)', () => {
  const originalLng = i18n.language;

  afterEach(async () => {
    await act(async () => {
      await i18n.changeLanguage(originalLng);
    });
  });

  it('muestra el título con i18n activo', async () => {
    await render(<HomeScreen />);
    expect(screen.getByTestId('home-screen')).toBeTruthy();
    expect(screen.getByText('Fixedfy')).toBeTruthy();
  });

  it.each([
    ['es', 'Cargando…', 'Operativo', 'Servicio degradado'],
    ['en', 'Loading…', 'Operational', 'Degraded service'],
  ] as const)('render completo en %p', async (lng, loading, healthy, degraded) => {
    await act(async () => {
      await i18n.changeLanguage(lng);
    });
    await render(<HomeScreen />);
    expect(screen.getByText('Fixedfy')).toBeTruthy();
    expect(screen.getByText(loading)).toBeTruthy();
    expect(screen.getByText(healthy)).toBeTruthy();
    expect(screen.getByText(degraded)).toBeTruthy();
  });
});
