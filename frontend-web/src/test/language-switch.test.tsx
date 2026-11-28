import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import i18n from '../i18n';
import { useUiStore } from '../stores/ui-store';
import { renderAppAt } from './render-app';

/**
 * T7.3 — cambio ES↔EN sin recarga: el mismo nodo del DOM persiste tras el
 * cambio (no hay remontaje ni reload) y los textos se actualizan in situ.
 */
describe('selector de idioma (T7.3)', () => {
  it('ES → EN actualiza los textos sin recargar la página', async () => {
    renderAppAt();
    const header = screen.getByRole('banner');
    const main = screen.getByRole('main');

    fireEvent.click(screen.getByRole('button', { name: 'EN' }));

    await waitFor(() => {
      expect(screen.getByText('Operational')).toBeInTheDocument();
      expect(screen.getByText('Degraded service')).toBeInTheDocument();
      expect(screen.getByTestId('loading-note')).toHaveTextContent('Loading…');
    });
    expect(screen.queryByText('Operativo')).not.toBeInTheDocument();

    // Sin recarga: misma identidad de nodos y misma documentación.
    expect(screen.getByRole('banner')).toBe(header);
    expect(screen.getByRole('main')).toBe(main);
    expect(i18n.language).toBe('en');
    expect(useUiStore.getState().language).toBe('en');
  });

  it('EN → ES vuelve a los textos en español', async () => {
    renderAppAt();
    fireEvent.click(screen.getByRole('button', { name: 'EN' }));
    await waitFor(() => {
      expect(screen.getByText('Operational')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: 'ES' }));
    await waitFor(() => {
      expect(screen.getByText('Operativo')).toBeInTheDocument();
    });
    expect(screen.queryByText('Degraded service')).not.toBeInTheDocument();
    expect(useUiStore.getState().language).toBe('es');
  });
});
