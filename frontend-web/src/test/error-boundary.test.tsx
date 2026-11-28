import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ErrorBoundary } from '../components/ErrorBoundary';
import i18n from '../i18n';

/** T7.1 — error boundary: fallback traducido + reintento sin recarga. */
let shouldThrow = true;

function FragileChild() {
  if (shouldThrow) {
    throw new Error('fallo de prueba');
  }
  return <p data-testid="child">contenido restaurado</p>;
}

describe('ErrorBoundary (T7.1)', () => {
  beforeEach(() => {
    shouldThrow = true;
    // React registra el error capturado en consola; se silencia en el test.
    vi.spyOn(console, 'error').mockImplementation(() => {
      /* intencionalmente vacío */
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('muestra common.error.generic y permite reintentar', () => {
    render(
      <ErrorBoundary>
        <FragileChild />
      </ErrorBoundary>,
    );

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Algo salió inesperado. Inténtalo de nuevo.');
    expect(screen.queryByTestId('child')).not.toBeInTheDocument();

    shouldThrow = false;
    fireEvent.click(screen.getByRole('button', { name: 'Reintentar' }));

    expect(screen.getByTestId('child')).toHaveTextContent('contenido restaurado');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('el fallback respeta el idioma activo (EN)', async () => {
    await i18n.changeLanguage('en');
    render(
      <ErrorBoundary>
        <FragileChild />
      </ErrorBoundary>,
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Something went wrong. Please try again.');
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });
});
