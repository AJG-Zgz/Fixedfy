import { render, type RenderResult } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { App } from '../app/App';

/** Render del shell con router en memoria (sin BrowserRouter ni recarga). */
export function renderAppAt(entry = '/'): RenderResult {
  return render(
    <MemoryRouter initialEntries={[entry]}>
      <App />
    </MemoryRouter>,
  );
}
