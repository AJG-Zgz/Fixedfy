import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import i18n from '../i18n';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { incidentsApi } from '../features/incidents/api/incidents-api';
import { useOperatorDenialStore } from '../features/incidents/lib/incident-capabilities';
import { usersApi } from '../features/users/api/users-api';
import { IncidentDetailPage } from '../features/incidents/pages/IncidentDetailPage';
import { INCIDENT_CREATED_STATE_KEY } from '../features/incidents/lib/incident-form';

/**
 * Página `/incidents/:id` — detalle (spec 006 US-3 + spec 007 §6, T5 web).
 *
 * Lo central además del render de 006: el GUARDIÁN ANTI-XSS de D2. La descripción
 * es Markdown crudo no confiable y debe pintarse como TEXTO PLANO: una descripción
 * con `<script>alert(1)</script>` se asserta literal en el DOM (cero nodos
 * `script`, cero `innerHTML` ejecutado, `window.alert` jamás invocado) y el
 * CSS del bloque (`white-space: pre-wrap`, ver `design-system`/styles §13) es
 * presentación, nunca parseo. También: metadatos del contrato, `updated-at`
 * null, 404 uniforme con acción de volver, y el aviso post-creación (state de
 * navegación) descartable.
 *
 * Spec 007: las secciones de ciclo de vida se gatean por el SONDEO de admin
 * (`GET /users`, D-T5-1), así que `users-api` se mockea también. En esta suite el
 * sondeo resuelve (TenantAdmin) → las acciones se renderizan; el store de
 * denegación observada se resetea entre tests (singleton de módulo).
 */
vi.mock('../features/incidents/api/incidents-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/incidents/api/incidents-api')>();
  return {
    ...actual,
    incidentsApi: {
      listIncidents: vi.fn(),
      createIncident: vi.fn(),
      getIncident: vi.fn(),
      transitionIncident: vi.fn(),
      assignIncident: vi.fn(),
      addIncidentComment: vi.fn(),
      // Spec 008 (T5): completa la interfaz `IncidentsApi` en el mock (la
      // sección de adjuntos solo usa estos en clics explícitos de esta suite).
      uploadIncidentAttachment: vi.fn(),
      downloadIncidentAttachment: vi.fn(),
    },
  };
});

vi.mock('../features/users/api/users-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/users/api/users-api')>();
  return {
    ...actual,
    usersApi: {
      listUsers: vi.fn(),
      inviteUser: vi.fn(),
      manageUser: vi.fn(),
    },
  };
});

const getMock = vi.mocked(incidentsApi.getIncident);
const listUsersMock = vi.mocked(usersApi.listUsers);

const MALICIOUS = [
  '<script>alert(1)</script>',
  '<img src=x onerror="alert(2)">',
  '',
  '**negrita** y [enlace](javascript:alert(3)) como texto plano',
].join('\n');

const DETAIL = {
  id: 'aaaaaaaa-0000-0000-0000-000000000001',
  reference: 'INC-000001',
  title: 'Impresora atascada en recepción',
  description: MALICIOUS,
  status: 'Open',
  'category-id': 'cat-hardware',
  'category-name': 'Hardware',
  'priority-id': 'pri-critica',
  'priority-name': 'Crítica',
  'created-by': 'cccccccc-0000-0000-0000-000000000003',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
  'updated-at': null,
} as const;

function renderAt(withCreatedState = false): ReturnType<typeof render> {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter
        initialEntries={[
          withCreatedState
            ? {
                pathname: `/incidents/${DETAIL.id}`,
                state: { [INCIDENT_CREATED_STATE_KEY]: true },
              }
            : `/incidents/${DETAIL.id}`,
        ]}
      >
        <Routes>
          <Route path="/incidents/:id" element={<IncidentDetailPage />} />
          <Route path="/incidents" element={<div data-testid="list-route" />} />
          <Route path="/login" element={<div data-testid="login-route" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

// Spy local: `window.alert` referenciado suelto dispara `unbound-method`; se
// guarda la instancia del spy para poder afirmar sobre sus llamadas.
let alertSpy: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  getMock.mockReset();
  getMock.mockResolvedValue(DETAIL);
  listUsersMock.mockReset();
  // Sondeo de capacidades + pool assignable resuelven (TenantAdmin): las secciones
  // 007 se renderizan; con `{items: []}` el selector manual muestra su hint.
  listUsersMock.mockResolvedValue({ items: [], totalCount: 0 });
  useOperatorDenialStore.setState({ sessionId: null, denied: false });
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-inc-detail',
    passwordChangeRequired: false,
    twoFactorRequired: false,
  });
  alertSpy = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
});

describe('IncidentDetailPage — render read-only (US-3, D7)', () => {
  it('pinta título, referencia, chip, taxonomía, creador y fechas', async () => {
    renderAt();

    const detail = await screen.findByTestId('incident-detail');
    expect(within(detail).getByText(DETAIL.title)).toBeInTheDocument();
    expect(within(detail).getByText('INC-000001')).toBeInTheDocument();
    expect(within(detail).getByText('Abierta')).toBeInTheDocument();
    expect(within(detail).getByText('Hardware')).toBeInTheDocument();
    expect(within(detail).getByText('Crítica')).toBeInTheDocument();
    expect(within(detail).getByText('reporter@fixedfy.test')).toBeInTheDocument();
    // updated-at null → texto traducido (006 no muta; 007 rellenará).
    expect(within(detail).getByTestId('incident-detail-updated')).toHaveTextContent('Sin cambios');
  });

  it('la descripción viaja en texto plano y conserva los saltos de línea', async () => {
    renderAt();
    const description = await screen.findByTestId('incident-detail-description');
    expect(description.textContent).toContain(MALICIOUS);
    // (El pre-wrap vive en `.incident-description` — styles.css §13; jsdom no
    // aplica CSS, pero el nodo de texto es idéntico al crudo: cero parseo.)
    expect(description.textContent).toContain('\n\n');
  });
});

describe('IncidentDetailPage — anti-XSS (D2: Markdown NUNCA es HTML)', () => {
  it('una descripción con <script> se muestra LITERAL: cero nodos script, cero innerHTML', async () => {
    const { container } = renderAt();
    const description = await screen.findByTestId('incident-detail-description');

    // 1) La cadena maliciosa está visible como TEXTO.
    expect(description).toHaveTextContent('<script>alert(1)</script>');
    expect(description).toHaveTextContent('<img src=x onerror="alert(2)">');
    // 2) NO hay ningún elemento script/img/ancla ejecutada en el documento.
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('a[href^="javascript:"]')).toBeNull();
    // 3) innerHTML de React: los `<` están escapados como texto, nunca nodos.
    expect(description.innerHTML).not.toContain('<script');
    expect(description.innerHTML).toContain('&lt;script&gt;');
    // 4) Ningún payload se ejecutó (spy local: `window.alert` referenciado suelto
    //    sería además un riesgo de scoping — lint unbound-method).
    expect(alertSpy).not.toHaveBeenCalled();
  });
});

describe('IncidentDetailPage — aviso post-creación (UX T5, ratificable)', () => {
  it('con state de navegación muestra el toast desechable', async () => {
    renderAt(true);
    const toast = await screen.findByTestId('incident-created-toast');
    expect(toast).toHaveTextContent('Incidencia creada correctamente.');
    fireEvent.click(within(toast).getByRole('button', { name: 'Cerrar aviso' }));
    await waitFor(() => {
      expect(screen.queryByTestId('incident-created-toast')).not.toBeInTheDocument();
    });
  });

  it('sin el state (recarga directa del detalle) el aviso NO se repite', async () => {
    renderAt(false);
    await screen.findByTestId('incident-detail');
    expect(screen.queryByTestId('incident-created-toast')).not.toBeInTheDocument();
  });
});

describe('IncidentDetailPage — errores (spec §5)', () => {
  it('el 404 IncidentNotFound (uniforme cross-tenant) traduce y ofrece volver a la lista', async () => {
    getMock.mockRejectedValue(new AuthApiError({ code: 'IncidentNotFound', status: 404 }));
    renderAt();

    const panel = await screen.findByTestId('incident-detail-error');
    expect(panel).toHaveTextContent('La incidencia no existe o ya no está disponible.');
    fireEvent.click(within(panel).getByRole('link', { name: 'Volver al tablero' }));
    expect(await screen.findByTestId('list-route')).toBeInTheDocument();
  });

  it('un 403 muestra el error traducido con reintento', async () => {
    getMock.mockRejectedValue(new AuthApiError({ code: 'Forbidden', status: 403 }));
    renderAt();
    const panel = await screen.findByTestId('incident-detail-error');
    expect(panel).toHaveTextContent('No tienes permiso para ver o crear incidencias.');
    fireEvent.click(within(panel).getByRole('button', { name: 'Reintentar' }));
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });
});

describe('IncidentDetailPage — sesión e i18n', () => {
  it('sesión anónima redirige a /login sin consultar', () => {
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
      twoFactorRequired: false,
    });
    renderAt();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
    expect(getMock).not.toHaveBeenCalled();
  });

  it('EN traduce el detalle', async () => {
    renderAt();
    await screen.findByTestId('incident-detail');
    await i18n.changeLanguage('en');
    expect(await screen.findByText('No changes yet')).toBeInTheDocument();
    expect(screen.getByText('Back to the board')).toBeInTheDocument();
    await i18n.changeLanguage('es');
  });
});
