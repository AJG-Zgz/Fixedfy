import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import i18n from '../i18n';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { incidentsApi, type IncidentDetail } from '../features/incidents/api/incidents-api';
import { useOperatorDenialStore } from '../features/incidents/lib/incident-capabilities';
import { usersApi, type UserListItem } from '../features/users/api/users-api';
import { IncidentDetailPage } from '../features/incidents/pages/IncidentDetailPage';

/**
 * Ciclo de vida en el detalle (spec 007 §6 US-1…US-4, tarea T5 web):
 * - ACCIONES por estado+ROL (matriz D5/D2 replicada en `incident-actions`):
 *   aristas visibles/ocultas, confirmación solo en Cerrar (terminal), y la
 *   CONVERGENCIA de la presunción de operador: un 403 `TransitionForbidden`
 *   degrada la vista de la sesión a Reporter (la UI condiciona render; la
 *   autoridad es el backend).
 * - ASIGNACIÓN: auto (round-robin) y manual (solo TenantAdmin, sondeo D-T5-1),
 *   panel de solo lectura si ya hay asignado (D7), 409/422 mapeados a `t()`.
 * - COMENTARIOS: público/interno según lo que DEVUELVE el detalle (D9 sin
 *   oráculo), toggle interno solo para operador, 403 `InternalCommentForbidden`
 *   degrada, formulario ausente en `Closed` (D8).
 * - TIMELINE: proyección read-only con etiquetas por acción (fallback unknown)
 *   y `summary` plano del backend.
 * - ANTI-XSS: comentarios y summary como TEXTO PLANO (cero `script`, cero
 *   `dangerouslySetInnerHTML`).
 *
 * Harness idéntico a `incidents-detail-page.test.tsx` (006): mocks de
 * `incidents-api` y `users-api` (sondeo de capacidades + pool assignable).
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
      // Spec 008 (T5): la sección de adjuntos del detalle añade estos dos
      // métodos al contrato de la capa; los mocks se completan para que el
      // harness quede idéntico a la interfaz `IncidentsApi`.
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
const transitionMock = vi.mocked(incidentsApi.transitionIncident);
const assignMock = vi.mocked(incidentsApi.assignIncident);
const commentMock = vi.mocked(incidentsApi.addIncidentComment);
const listUsersMock = vi.mocked(usersApi.listUsers);

const INC = 'aaaaaaaa-0000-0000-0000-000000000001';

const AGENT: UserListItem = {
  id: 'usr-agent',
  email: 'agent@fixedfy.test',
  role: 'Agent',
  status: 'active',
  'created-at': '2026-12-01T09:00:00Z',
};
const ADMIN: UserListItem = {
  id: 'usr-admin',
  email: 'admin@fixedfy.test',
  role: 'TenantAdmin',
  status: 'active',
  'created-at': '2026-12-01T08:00:00Z',
};

function detailFixture(overrides: Partial<IncidentDetail> = {}): IncidentDetail {
  return {
    id: INC,
    reference: 'INC-000001',
    title: 'Impresora atascada en recepción',
    description: 'Descripción base.',
    status: 'Open',
    'category-id': 'cat-1',
    'category-name': 'Hardware',
    'priority-id': 'pri-1',
    'priority-name': 'Crítica',
    'assigned-to': null,
    'assigned-to-email': null,
    'assigned-at': null,
    comments: [],
    timeline: [],
    'created-by': 'usr-reporter',
    'created-by-email': 'reporter@fixedfy.test',
    'created-at': '2026-12-16T10:00:00Z',
    'updated-at': null,
    ...overrides,
  };
}

function renderPage(): ReturnType<typeof render> {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[`/incidents/${INC}`]}>
        <Routes>
          <Route path="/incidents/:id" element={<IncidentDetailPage />} />
          <Route path="/incidents" element={<div data-testid="list-route" />} />
          <Route path="/login" element={<div data-testid="login-route" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

/** El sondeo de capacidades responde como TenantAdmin (200) con pool lleno. */
function asAdmin(): void {
  listUsersMock.mockImplementation((filters) => {
    if (filters.role === 'Agent') {
      return Promise.resolve({ items: [AGENT], totalCount: 1 });
    }
    if (filters.role === 'TenantAdmin') {
      return Promise.resolve({ items: [ADMIN], totalCount: 1 });
    }
    return Promise.resolve({ items: [], totalCount: 0 });
  });
}

/** El sondeo 403 `Forbidden`: Agent o Reporter (indistinguibles por lectura). */
function asNonAdmin(): void {
  listUsersMock.mockRejectedValue(new AuthApiError({ code: 'Forbidden', status: 403 }));
}

function esMediumDateTime(iso: string): string {
  return new Intl.DateTimeFormat('es', { dateStyle: 'medium', timeStyle: 'short' }).format(
    new Date(iso),
  );
}

beforeEach(() => {
  getMock.mockReset();
  transitionMock.mockReset();
  assignMock.mockReset();
  commentMock.mockReset();
  listUsersMock.mockReset();
  asAdmin();
  getMock.mockResolvedValue(detailFixture());
  useOperatorDenialStore.setState({ sessionId: null, denied: false });
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-inc-lifecycle',
    passwordChangeRequired: false,
    twoFactorRequired: false,
  });
});

describe('acciones por estado+rol (US-1, D5/D2 — visible/oculto)', () => {
  it('TenantAdmin sobre Open: «Iniciar trabajo» visible; Cerrar/Reabrir ocultos (no deshabilitados)', async () => {
    renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    expect(within(bar).getByRole('button', { name: 'Iniciar trabajo' })).toBeInTheDocument();
    expect(within(bar).queryByRole('button', { name: 'Cerrar' })).not.toBeInTheDocument();
    expect(within(bar).queryByRole('button', { name: 'Reabrir' })).not.toBeInTheDocument();
    expect(within(bar).queryByRole('button', { name: 'Resolver' })).not.toBeInTheDocument();
  });

  it('TenantAdmin sobre InProgress: solo «Resolver»; sobre Closed: barra ausente (terminal)', async () => {
    getMock.mockResolvedValue(detailFixture({ status: 'InProgress' }));
    const first = renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    expect(within(bar).getByRole('button', { name: 'Resolver' })).toBeInTheDocument();
    expect(within(bar).queryByRole('button', { name: 'Iniciar trabajo' })).not.toBeInTheDocument();
    expect(within(bar).queryByRole('button', { name: 'Reabrir' })).not.toBeInTheDocument();
    first.unmount();

    getMock.mockResolvedValue(detailFixture({ status: 'Closed' }));
    renderPage();
    await screen.findByTestId('incident-detail');
    expect(screen.queryByTestId('incident-action-bar')).not.toBeInTheDocument();
  });

  it('TenantAdmin sobre Resolved: «Cerrar» con confirmación inline y «Reabrir» directo (D1/D2)', async () => {
    getMock.mockResolvedValue(detailFixture({ status: 'Resolved' }));
    renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    expect(transitionMock).not.toHaveBeenCalled();

    fireEvent.click(within(bar).getByRole('button', { name: 'Cerrar' }));
    const group = within(bar).getByTestId('incident-action-confirm');
    expect(group).toHaveTextContent(
      'Cerrar la incidencia definitivamente: en esta versión no se podrá reabrir. ¿Seguro?',
    );

    fireEvent.click(within(group).getByRole('button', { name: 'Cancelar' }));
    expect(screen.queryByTestId('incident-action-confirm')).not.toBeInTheDocument();

    fireEvent.click(within(bar).getByRole('button', { name: 'Cerrar' }));
    fireEvent.click(
      within(within(bar).getByTestId('incident-action-confirm')).getByRole('button', {
        name: 'Confirmar cierre',
      }),
    );
    await waitFor(() => {
      expect(transitionMock).toHaveBeenCalledWith(INC, 'closed');
    });

    fireEvent.click(within(bar).getByRole('button', { name: 'Reabrir' }));
    await waitFor(() => {
      expect(transitionMock).toHaveBeenCalledWith(INC, 'open');
    });
  });

  it('no-admin sobre Open ve «Iniciar trabajo» (presunción de operador), SIN selector manual', async () => {
    asNonAdmin();
    renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    expect(within(bar).getByRole('button', { name: 'Iniciar trabajo' })).toBeInTheDocument();
    expect(screen.queryByTestId('incident-assign-apply')).not.toBeInTheDocument();
  });

  it('CONVERGENCIA: 403 TransitionForbidden degrada la vista a Reporter (aristas de operador ocultas)', async () => {
    asNonAdmin();
    transitionMock.mockRejectedValue(new AuthApiError({ code: 'TransitionForbidden', status: 403 }));
    renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    fireEvent.click(within(bar).getByRole('button', { name: 'Iniciar trabajo' }));

    // El panel de error PERVIVE (explica el porqué)…
    const alert = await screen.findByTestId('incident-actions-error');
    expect(alert).toHaveTextContent('No tienes permiso para realizar este cambio de estado.');
    // …pero las aristas de operador DESAPARECEN para el resto de la sesión
    // (convergencia tras la denegación observada; Open sin Reporter-edge → sin
    // botones) y la asignación también se oculta.
    await waitFor(() => {
      expect(within(bar).queryByRole('button', { name: 'Iniciar trabajo' })).not.toBeInTheDocument();
    });
    expect(screen.queryByTestId('incident-assign-auto')).not.toBeInTheDocument();
    // …y el toggle «Interno» del formulario también.
    expect(screen.queryByRole('checkbox', { name: /Interno/ })).not.toBeInTheDocument();
  });

  it('estado desconocido del contrato: barra ausente (fail-closed) y chip «Estado desconocido»', async () => {
    getMock.mockResolvedValue(detailFixture({ status: 'AwaitingApproval' }));
    renderPage();
    await screen.findByTestId('incident-detail');
    expect(screen.queryByTestId('incident-action-bar')).not.toBeInTheDocument();
    expect(screen.getByTestId('incident-status-badge')).toHaveTextContent('Estado desconocido');
  });
});

describe('transición — éxito y errores mapeados (US-1)', () => {
  it('200: invalida el detalle (relee estado canónico con timeline)', async () => {
    transitionMock.mockResolvedValue({ status: 'InProgress' });
    getMock.mockResolvedValue(detailFixture({ status: 'Open' }));
    renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    fireEvent.click(within(bar).getByRole('button', { name: 'Iniciar trabajo' }));
    await waitFor(() => {
      expect(transitionMock).toHaveBeenCalledWith(INC, 'in-progress');
    });
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
    expect(screen.queryByTestId('incident-actions-error')).not.toBeInTheDocument();
  });

  it('409 InvalidTransition (máquina/carrera): mensaje t() y re-sincronización del detalle', async () => {
    transitionMock.mockRejectedValue(new AuthApiError({ code: 'InvalidTransition', status: 409 }));
    renderPage();
    const bar = await screen.findByTestId('incident-action-bar');
    fireEvent.click(within(bar).getByRole('button', { name: 'Iniciar trabajo' }));
    const alert = await screen.findByTestId('incident-actions-error');
    expect(alert).toHaveTextContent(
      'Ese cambio de estado no es válido para el estado actual de la incidencia (o alguien la modificó antes). Vuelve a intentarlo.',
    );
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });
});

describe('asignación — panel, auto y manual (US-2)', () => {
  it('sin asignar (señal canónica assigned-to:null) → «Sin asignar» + auto + selector manual (admin)', async () => {
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    expect(within(panel).getByTestId('incident-assign-state')).toHaveTextContent('Sin asignar');
    expect(within(panel).getByRole('button', { name: 'Asignar siguiente (auto)' })).toBeInTheDocument();
    // El pool llega por dos lecturas `GET /users` (role=Agent/TenantAdmin): el
    // selector aparece CUANDO resuelven (findBy, no getBy — sin flakes).
    const select = await within(panel).findByLabelText('Persona para la asignación');
    // Opciones Agent + TenantAdmin activas (pool extendido del manual).
    expect(within(select).getByRole('option', { name: 'agent@fixedfy.test · Agente' })).toBeInTheDocument();
    expect(within(select).getByRole('option', { name: 'admin@fixedfy.test · Administrador' })).toBeInTheDocument();
  });

  it('manual: «Asignar» deshabilitado sin selección; al elegir, assignIncident({assigneeId})', async () => {
    assignMock.mockResolvedValue({ 'assigned-to': AGENT.id });
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    await within(panel).findByLabelText('Persona para la asignación');
    const apply = within(panel).getByTestId('incident-assign-apply');
    expect(apply).toBeDisabled();
    fireEvent.change(within(panel).getByLabelText('Persona para la asignación'), {
      target: { value: AGENT.id },
    });
    fireEvent.click(apply);
    await waitFor(() => {
      expect(assignMock).toHaveBeenCalledWith(INC, { assigneeId: AGENT.id });
    });
  });

  it('auto: assignIncident({auto:true}) e invalida el detalle', async () => {
    assignMock.mockResolvedValue({ 'assigned-to': AGENT.id });
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    fireEvent.click(within(panel).getByTestId('incident-assign-auto'));
    await waitFor(() => {
      expect(assignMock).toHaveBeenCalledWith(INC, { auto: true });
    });
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });

  it('409 AlreadyAssigned y 422 EmptyAgentPool/InvalidAssignee traducidos (mensajes por código)', async () => {
    assignMock
      .mockRejectedValueOnce(new AuthApiError({ code: 'AlreadyAssigned', status: 409 }))
      .mockRejectedValueOnce(new AuthApiError({ code: 'EmptyAgentPool', status: 422 }))
      .mockRejectedValueOnce(new AuthApiError({ code: 'InvalidAssignee', status: 422 }));
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    const state = within(panel).getByTestId('incident-assign-state');

    fireEvent.click(within(panel).getByTestId('incident-assign-auto'));
    expect(await within(panel).findByText('Otra persona ya tomó esta incidencia.')).toBeInTheDocument();
    // El 409 re-invalida: el asignado real se relee junto al mensaje.
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
    expect(state).toBeInTheDocument();

    fireEvent.click(within(panel).getByTestId('incident-assign-auto'));
    expect(await within(panel).findByText('Tu organización no tiene agentes activos a los que asignar.')).toBeInTheDocument();

    fireEvent.click(within(panel).getByTestId('incident-assign-auto'));
    expect(await within(panel).findByText('La persona seleccionada no puede recibir incidencias (debe ser un agente o administrador activo).')).toBeInTheDocument();
  });

  it('ya asignada (D7): panel de solo lectura, SIN acciones de reasignación', async () => {
    getMock.mockResolvedValue(
      detailFixture({
        'assigned-to': AGENT.id,
        'assigned-to-email': AGENT.email,
        'assigned-at': '2026-12-16T10:05:00Z',
      }),
    );
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    expect(within(panel).getByTestId('incident-assign-state')).toHaveTextContent(
      `Asignada a ${AGENT.email}`,
    );
    expect(within(panel).getByTestId('incident-assign-state')).toHaveTextContent(
      `Asignada el ${esMediumDateTime('2026-12-16T10:05:00Z')}`,
    );
    expect(within(panel).queryByTestId('incident-assign-auto')).not.toBeInTheDocument();
    expect(within(panel).queryByTestId('incident-assign-apply')).not.toBeInTheDocument();
  });

  it('assigned-to con email no resuelto ("") → fallback «sin email disponible» (señal canónica: assigned-to)', async () => {
    getMock.mockResolvedValue(
      detailFixture({ 'assigned-to': AGENT.id, 'assigned-to-email': '', 'assigned-at': null }),
    );
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    expect(within(panel).getByTestId('incident-assign-state')).toHaveTextContent(
      'Asignada (sin email disponible)',
    );
    expect(within(panel).queryByTestId('incident-assign-auto')).not.toBeInTheDocument();
  });

  it('pool vacío (admin): hint traducido, sin selector inútil', async () => {
    listUsersMock.mockResolvedValue({ items: [], totalCount: 0 });
    renderPage();
    const panel = await screen.findByTestId('incident-assign-panel');
    expect(await within(panel).findByText('No hay agentes ni administradores activos para asignar.')).toBeInTheDocument();
    expect(within(panel).queryByLabelText('Persona para la asignación')).not.toBeInTheDocument();
  });
});

describe('comentarios — público/interno y visibilidad (US-3, D8/D9)', () => {
  it('render de la conversación del detalle con marca interna solo donde existe', async () => {
    getMock.mockResolvedValue(
      detailFixture({
        comments: [
          {
            id: 'cm-1',
            'author-email': 'reporter@fixedfy.test',
            body: 'No imprime desde ayer.',
            'is-internal': false,
            'created-at': '2026-12-16T10:02:00Z',
          },
          {
            id: 'cm-2',
            'author-email': 'agent@fixedfy.test',
            body: 'Revisado el equipo: cable malo.',
            'is-internal': true,
            'created-at': '2026-12-16T10:06:00Z',
          },
        ],
      }),
    );
    renderPage();
    const section = await screen.findByTestId('incident-comments');
    expect(within(section).getByTestId('incident-comment-cm-1')).toHaveTextContent(
      'No imprime desde ayer.',
    );
    expect(within(section).queryByTestId('incident-comment-cm-1')).not.toHaveTextContent('Interno');
    const internal = within(section).getByTestId('incident-comment-cm-2');
    expect(internal).toHaveTextContent('Revisado el equipo: cable malo.');
    // La señal viaja TAMBIÉN por texto (WCAG 1.4.1), no solo por color.
    expect(within(internal).getByText('Interno')).toBeInTheDocument();
    expect(within(internal).getByText('agent@fixedfy.test')).toBeInTheDocument();
  });

  it('Reporter (detalle filtrado por el backend): ningún interno aparece ni como presencia (sin oráculo)', async () => {
    // El DETALLE del Reporter no incluye los internos: la UI no puede inventarlos.
    getMock.mockResolvedValue(
      detailFixture({
        comments: [
          { id: 'cm-1', 'author-email': 'reporter@fixedfy.test', body: 'Público.', 'is-internal': false, 'created-at': '2026-12-16T10:02:00Z' },
        ],
      }),
    );
    renderPage();
    const section = await screen.findByTestId('incident-comments');
    expect(within(section).getAllByTestId(/^incident-comment-cm/)).toHaveLength(1);
    expect(within(section).queryByText('Interno')).not.toBeInTheDocument();
  });

  it('envío público: zod 1..5000, addIncidentComment({isInternal:false}) y relectura del detalle', async () => {
    commentMock.mockResolvedValue({ id: 'cm-new', 'is-internal': false });
    renderPage();
    const form = await screen.findByTestId('incident-comment-form');
    fireEvent.click(within(form).getByRole('button', { name: 'Comentar' }));
    expect(await within(form).findByText('Escribe un comentario.')).toBeInTheDocument();
    expect(commentMock).not.toHaveBeenCalled();

    fireEvent.change(within(form).getByLabelText('Nuevo comentario'), {
      target: { value: 'Revisado el equipo.' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Comentar' }));
    await waitFor(() => {
      expect(commentMock).toHaveBeenCalledWith(INC, { body: 'Revisado el equipo.', isInternal: false });
    });
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
    expect(within(form).getByLabelText('Nuevo comentario')).toHaveValue('');
  });

  it('toggle «Interno» (operador): visible para Agent/Admin presuntivo, viaja is-internal:true', async () => {
    commentMock.mockResolvedValue({ id: 'cm-new', 'is-internal': true });
    renderPage();
    const form = await screen.findByTestId('incident-comment-form');
    const toggle = within(form).getByRole('checkbox', { name: /Interno/ });
    expect(toggle).toBeInTheDocument();
    fireEvent.click(toggle);
    // El hint reactivo vive en el propio <form> (no en el objeto `within`).
    expect(form).toHaveTextContent('No será visible para los reporteros.');
    fireEvent.change(within(form).getByLabelText('Nuevo comentario'), {
      target: { value: 'Nota interna.' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Comentar' }));
    await waitFor(() => {
      expect(commentMock).toHaveBeenCalledWith(INC, { body: 'Nota interna.', isInternal: true });
    });
  });

  it('403 InternalCommentForbidden degrada la vista (convergencia): el toggle desaparece', async () => {
    asNonAdmin();
    commentMock.mockRejectedValue(
      new AuthApiError({ code: 'InternalCommentForbidden', status: 403 }),
    );
    renderPage();
    const form = await screen.findByTestId('incident-comment-form');
    fireEvent.click(within(form).getByRole('checkbox', { name: /Interno/ }));
    fireEvent.change(within(form).getByLabelText('Nuevo comentario'), {
      target: { value: 'Intento interno.' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Comentar' }));
    expect(await screen.findByTestId('incident-comment-error')).toHaveTextContent(
      'No tienes permiso para escribir comentarios internos.',
    );
    await waitFor(() => {
      expect(screen.queryByRole('checkbox', { name: /Interno/ })).not.toBeInTheDocument();
    });
  });

  it('Closed (D8): el formulario de comentario NO se monta (oculto, no deshabilitado)', async () => {
    getMock.mockResolvedValue(detailFixture({ status: 'Closed' }));
    renderPage();
    await screen.findByTestId('incident-detail');
    expect(screen.queryByTestId('incident-comment-form')).not.toBeInTheDocument();
    // La conversación y el historial siguen legibles.
    expect(screen.getByTestId('incident-comments')).toBeInTheDocument();
    expect(screen.getByTestId('incident-timeline')).toBeInTheDocument();
  });
});

describe('timeline (US-4) y anti-XSS', () => {
  it('render DESC del detalle con etiquetas por acción, actor-email y summary estructurado', async () => {
    getMock.mockResolvedValue(
      detailFixture({
        timeline: [
          { at: '2026-12-16T10:06:00Z', action: 'IncidentCommented', 'actor-email': 'agent@fixedfy.test', summary: 'Comentario (interno)' },
          { at: '2026-12-16T10:05:00Z', action: 'IncidentStateChanged', 'actor-email': 'agent@fixedfy.test', summary: 'Estado: de Open a InProgress' },
          { at: '2026-12-16T09:50:00Z', action: 'IncidentDeleted', 'actor-email': '', summary: 'Sin etiqueta conocida' },
        ],
      }),
    );
    renderPage();
    const timeline = await screen.findByTestId('incident-timeline');
    const entries = within(timeline).getAllByRole('listitem');
    expect(entries).toHaveLength(3);
    // Orden de entrega del backend respetado (no se reordena).
    expect(entries[0]).toHaveTextContent('Comentario');
    expect(entries[0]).toHaveTextContent('Comentario (interno)');
    expect(entries[1]).toHaveTextContent('Cambio de estado');
    expect(entries[1]).toHaveTextContent('Estado: de Open a InProgress');
    expect(entries[1]).toHaveTextContent(esMediumDateTime('2026-12-16T10:05:00Z'));
    // Acción fuera del catálogo → fallback traducido, nunca crudo técnico sin pasar por t().
    expect(entries[2]).toHaveTextContent('Actualización');
    expect(entries[2]).not.toHaveTextContent('IncidentDeleted');
    // actor-email vacío (id no resuelto) → fallback «Sin actor».
    expect(entries[2]).toHaveTextContent('Sin actor');
  });

  it('timeline vacío: mensaje traducido (no lista vacía muda)', async () => {
    renderPage();
    const timeline = await screen.findByTestId('incident-timeline');
    expect(within(timeline).getByText('Todavía no hay entradas en el historial.')).toBeInTheDocument();
  });

  it('ANTI-XSS: comentarios y summary maliciosos se pintan LITERALES (cero nodos script/img)', async () => {
    const payload = '<script>alert(1)</script> <img src=x onerror="alert(2)">';
    getMock.mockResolvedValue(
      detailFixture({
        comments: [{ id: 'cm-x', 'author-email': 'agent@fixedfy.test', body: payload, 'is-internal': false, 'created-at': '2026-12-16T10:06:00Z' }],
        timeline: [{ at: '2026-12-16T10:06:00Z', action: 'IncidentCommented', 'actor-email': 'agent@fixedfy.test', summary: payload }],
      }),
    );
    const alertSpy = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
    const { container } = renderPage();

    const comment = await screen.findByTestId('incident-comment-cm-x');
    expect(comment).toHaveTextContent(payload);
    expect(comment.querySelector('script')).toBeNull();
    expect(comment.querySelector('img')).toBeNull();
    expect(comment.innerHTML).toContain('&lt;script&gt;');

    const entry = await screen.findByTestId('incident-timeline-entry-IncidentCommented');
    expect(entry).toHaveTextContent(payload);
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(alertSpy).not.toHaveBeenCalled();
  });
});

describe('capacidades: fail-closed mientras el sondeo no resuelve', () => {
  it('sondeo pendiente: sin barra de acciones ni formulario de comentario (asignación sin botones)', async () => {
    listUsersMock.mockReturnValue(new Promise(() => undefined));
    renderPage();
    await screen.findByTestId('incident-detail');
    expect(screen.queryByTestId('incident-action-bar')).not.toBeInTheDocument();
    expect(screen.queryByTestId('incident-comment-form')).not.toBeInTheDocument();
    const panel = screen.getByTestId('incident-assign-panel');
    expect(within(panel).queryByTestId('incident-assign-auto')).not.toBeInTheDocument();
  });

  it('sondeo caído por red (no-403): también fail-closed (el 403 de rol es la única señal negativa usable)', async () => {
    listUsersMock.mockRejectedValue(new AuthApiError({ code: 'NetworkError', status: 0 }));
    renderPage();
    await screen.findByTestId('incident-detail');
    expect(screen.queryByTestId('incident-action-bar')).not.toBeInTheDocument();
    expect(screen.queryByTestId('incident-comment-form')).not.toBeInTheDocument();
  });
});

describe('i18n ES/EN del ciclo de vida', () => {
  it('EN traduce acciones, asignación, comentarios e historial', async () => {
    renderPage();
    await screen.findByTestId('incident-action-bar');
    await i18n.changeLanguage('en');
    expect(await screen.findByRole('button', { name: 'Start work' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Assign next (auto)' })).toBeInTheDocument();
    expect(screen.getByText('Assignment')).toBeInTheDocument();
    expect(screen.getByText('Comments')).toBeInTheDocument();
    expect(screen.getByText('History')).toBeInTheDocument();
    expect(screen.getByText('No comments yet.')).toBeInTheDocument();
    await i18n.changeLanguage('es');
    expect(await screen.findByRole('button', { name: 'Iniciar trabajo' })).toBeInTheDocument();
  });
});
