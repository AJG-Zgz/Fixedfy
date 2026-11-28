import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { renderAppAt } from './render-app';

/** T7.1 — render del shell: providers, layout, info screen y selector visible. */
describe('shell del layout (T7.1)', () => {
  it('renderiza título, pantalla informativa y textos en ES por defecto', () => {
    renderAppAt();
    expect(screen.getByRole('heading', { level: 1, name: 'Fixedfy' })).toBeInTheDocument();
    // ES es el idioma por defecto (spec 001 §7).
    expect(screen.getByText('Operativo')).toBeInTheDocument();
    expect(screen.getByText('Servicio degradado')).toBeInTheDocument();
    expect(screen.getByTestId('loading-note')).toHaveTextContent('Cargando…');
    expect(document.title).toBe('Fixedfy');
  });

  it('muestra el selector ES/EN visible con ES activo', () => {
    renderAppAt();
    expect(screen.getByRole('group')).toBeInTheDocument();
    const es = screen.getByRole('button', { name: 'ES' });
    const en = screen.getByRole('button', { name: 'EN' });
    expect(es).toBeVisible();
    expect(en).toBeVisible();
    expect(es).toHaveAttribute('aria-pressed', 'true');
    expect(en).toHaveAttribute('aria-pressed', 'false');
  });

  it('las rutas desconocidas redirigen a la pantalla inicial', () => {
    renderAppAt('/ruta-inexistente');
    expect(screen.getByRole('heading', { level: 1, name: 'Fixedfy' })).toBeInTheDocument();
    expect(screen.getByText('Operativo')).toBeInTheDocument();
  });
});
