/**
 * Spec 006 T6 — integración de la capa de datos: `TicketingProvider` + hooks
 * (`ticketing-queries.ts`) con caché/contexto REALES y la API mockeada. La
 * caché vive DENTRO del provider (igual que la app: el provider está en el
 * layout raíz y sobrevive a navegar entre pantallas), así que el harness deja
 * UN solo provider montado y alterna los hijos con estado local — remontar un
 * probe no crea otra caché. Cubre: keys con sessionId derivado del JWT,
 * cache-hit por TTL, cambio de página, siembra del 201 + invalidación de la
 * lista (D3) sin `getIncident`, sesión ausente, reintento tras error y
 * `deriveTicketingSessionId` (sub → tenant_id → 'session').
 * Patrón 004: los módulos de auth se mockean (la red real se ejercita en
 * `ticketing-api.test.ts` con fetch inyectado).
 */
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import React from 'react';
import { Pressable, Text, View } from 'react-native';

import { ticketingApi } from '@/features/ticketing/ticketing-api';
import {
  deriveTicketingSessionId,
  TicketingProvider,
} from '@/features/ticketing/ticketing-context';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import {
  useAddIncidentComment,
  useAssignIncident,
  useCreateIncident,
  useIncidentDetail,
  useIncidentsPage,
  useTransitionIncident,
  useUploadIncidentAttachment,
} from '@/features/ticketing/ticketing-queries';

const mockAuth = { authenticated: true };
const mockToken = { token: null as string | null };

jest.mock('@/features/auth/session-context', () => ({
  useSession: () => ({ authenticated: mockAuth.authenticated }),
}));
jest.mock('@/features/auth/auth-service', () => ({
  getAccessToken: () => mockToken.token,
}));
jest.mock('@/features/ticketing/ticketing-api', () => ({
  ticketingApi: {
    listIncidents: jest.fn(),
    getIncident: jest.fn(),
    createIncident: jest.fn(),
    listCategories: jest.fn(),
    listPriorities: jest.fn(),
    transitionIncident: jest.fn(),
    assignIncident: jest.fn(),
    addComment: jest.fn(),
    uploadIncidentAttachment: jest.fn(),
  },
}));

jest.setTimeout(30000);

const listIncidentsMock = ticketingApi.listIncidents as jest.MockedFunction<typeof ticketingApi.listIncidents>;
const getIncidentMock = ticketingApi.getIncident as jest.MockedFunction<typeof ticketingApi.getIncident>;
const createIncidentMock = ticketingApi.createIncident as jest.MockedFunction<typeof ticketingApi.createIncident>;
const transitionApiMock = ticketingApi.transitionIncident as jest.MockedFunction<typeof ticketingApi.transitionIncident>;
const assignApiMock = ticketingApi.assignIncident as jest.MockedFunction<typeof ticketingApi.assignIncident>;
const addCommentApiMock = ticketingApi.addComment as jest.MockedFunction<typeof ticketingApi.addComment>;
const uploadApiMock = ticketingApi.uploadIncidentAttachment as jest.MockedFunction<
  typeof ticketingApi.uploadIncidentAttachment
>;

const PAGE_FIXTURE = {
  items: [{ id: 'inc-uuid-1', reference: 'INC-000001' }],
  page: 1,
  pageSize: 20,
  totalCount: 1,
};

const INCIDENT_FIXTURE = {
  id: 'inc-uuid-1',
  reference: 'INC-000001',
  title: 'Impresora',
  description: 'd',
  status: 'Open',
};

/** JWT sintético: solo interesa el payload (decodificación sin verificación). */
function jwtOf(payload: Record<string, unknown>): string {
  const segment = (value: string) => Buffer.from(value).toString('base64url');
  return `${segment('{"alg":"RS256"}')}.${segment(JSON.stringify(payload))}.firma`;
}

function ListProbe({ page = 1 }: { readonly page?: number }) {
  const state = useIncidentsPage(page, 20);
  return (
    <View testID={`list-probe-${String(page)}`}>
      <Text testID="list-status">{state.status}</Text>
      <Text testID="list-error">{state.error?.code ?? ''}</Text>
      <Text testID="list-count">{String(state.data?.items.length ?? 0)}</Text>
      <Text testID="list-refreshing">{String(state.refreshing)}</Text>
      <Pressable testID="list-refetch" onPress={state.refetch}>
        <Text>refetch</Text>
      </Pressable>
    </View>
  );
}

function DetailProbe({ id }: { readonly id: string }) {
  const state = useIncidentDetail(id);
  return (
    <View testID="detail-probe">
      <Text testID="detail-status">{state.status}</Text>
      <Text testID="detail-reference">{state.data?.reference ?? ''}</Text>
      <Text testID="detail-error">{state.error?.code ?? ''}</Text>
    </View>
  );
}

function CreateProbe({ onDone }: { readonly onDone?: () => void }) {
  const { submitting, submit } = useCreateIncident();
  const [createdId, setCreatedId] = React.useState('');
  return (
    <View testID="create-probe">
      <Text testID="create-submitting">{String(submitting)}</Text>
      <Text testID="create-result">{createdId}</Text>
      <Pressable
        testID="create-press"
        onPress={() => {
          void submit({ title: 't', description: 'd', categoryId: 'c1', priorityId: 'p1' })
            .then((result) => {
              setCreatedId(result.incidentId);
              onDone?.();
            })
            .catch(() => {
              setCreatedId('error');
            });
        }}
      >
        <Text>create</Text>
      </Pressable>
    </View>
  );
}

/** Un solo provider vivo; `children` cambia sin recrear la caché. */
function Harness({ children }: { readonly children: React.ReactNode }) {
  return <TicketingProvider>{children}</TicketingProvider>;
}

describe('ticketing-queries + provider (spec 006 §7)', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    mockAuth.authenticated = true;
    mockToken.token = jwtOf({ sub: 'user-1', tenant_id: 'org-1' });
    listIncidentsMock.mockResolvedValue(PAGE_FIXTURE);
  });

  it('Lista_OK: una llamada con {page:1,pageSize:20} y success', async () => {
    await render(
      <Harness>
        <ListProbe />
      </Harness>,
    );
    await waitFor(() => {
      expect(screen.getByTestId('list-status').children).toContain('success');
    });
    expect(listIncidentsMock).toHaveBeenCalledTimes(1);
    expect(listIncidentsMock).toHaveBeenCalledWith({ page: 1, pageSize: 20 });
    expect(screen.getByTestId('list-count').children).toContain('1');
  });

  it('CacheHit: remontar el hijo dentro del MISMO provider no regenera la petición', async () => {
    // El provider sobrevive (como el layout raíz); solo se desmonta/re-monta
    // el consumer → la caché con TTL fresco sirve sin red.
    function Toggle() {
      const [visible, setVisible] = React.useState(true);
      return (
        <Harness>
          {visible ? <ListProbe /> : null}
          <Pressable testID="toggle" onPress={() => setVisible((v) => !v)}>
            <Text>toggle</Text>
          </Pressable>
        </Harness>
      );
    }
    await render(<Toggle />);
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(1);
    });

    await fireEvent.press(screen.getByTestId('toggle')); // oculta (desmonta probe)
    await fireEvent.press(screen.getByTestId('toggle')); // re-monta probe
    await waitFor(() => {
      expect(screen.getByTestId('list-status').children).toContain('success');
    });
    expect(listIncidentsMock).toHaveBeenCalledTimes(1); // cache-hit, cero red nueva
  });

  it('CambioDePagina: key nueva (page en la key) → red nueva', async () => {
    await render(
      <Harness>
        <ListProbe page={1} />
        <ListProbe page={2} />
      </Harness>,
    );
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
    expect(listIncidentsMock).toHaveBeenCalledWith({ page: 1, pageSize: 20 });
    expect(listIncidentsMock).toHaveBeenCalledWith({ page: 2, pageSize: 20 });
  });

  it('Crear: siembra el detalle y barre la lista (inválidación D3, sin getIncident)', async () => {
    createIncidentMock.mockResolvedValue({ incident: INCIDENT_FIXTURE, incidentId: 'inc-uuid-1' });
    function Flow() {
      const [showDetail, setShowDetail] = React.useState(false);
      return (
        <Harness>
          <ListProbe />
          <CreateProbe onDone={() => setShowDetail(true)} />
          {showDetail ? <DetailProbe id="inc-uuid-1" /> : null}
        </Harness>
      );
    }
    await render(<Flow />);
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(1);
    });

    await fireEvent.press(screen.getByTestId('create-press'));
    await waitFor(() => {
      expect(createIncidentMock).toHaveBeenCalledWith({
        title: 't',
        description: 'd',
        categoryId: 'c1',
        priorityId: 'p1',
      });
    });
    // La lista montada se re-carga por la invalidación del prefijo, y el
    // detalle re-montado sale del caché SEMBRADO por el 201 (D3 + siembra).
    await waitFor(() => {
      expect(screen.getByTestId('create-result').children).toContain('inc-uuid-1');
    });
    await waitFor(() => {
      expect(screen.getByTestId('detail-status').children).toContain('success');
    });
    expect(screen.getByTestId('detail-reference').children).toContain('INC-000001');
    expect(getIncidentMock).not.toHaveBeenCalled();
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
  });

  it('SinSesión → SessionExpired sin tocar la API', async () => {
    mockAuth.authenticated = false;
    await render(
      <Harness>
        <ListProbe />
      </Harness>,
    );
    await waitFor(() => {
      expect(screen.getByTestId('list-status').children).toContain('error');
    });
    expect(screen.getByTestId('list-error').children).toContain('SessionExpired');
    expect(listIncidentsMock).not.toHaveBeenCalled();
  });

  it('ErrorTraducido + refetch: NetworkError en pantalla y reintento real', async () => {
    listIncidentsMock.mockRejectedValueOnce(new TicketingApiError({ code: 'NetworkError', status: 0 }));
    await render(
      <Harness>
        <ListProbe />
      </Harness>,
    );
    await waitFor(() => {
      expect(screen.getByTestId('list-error').children).toContain('NetworkError');
    });

    await act(async () => {
      await fireEvent.press(screen.getByTestId('list-refetch'));
    });
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
    await waitFor(() => {
      expect(screen.getByTestId('list-status').children).toContain('success');
    });
  });

  it('DetalleSinId → IncidentNotFound uniforme sin red (ruta degenerada)', async () => {
    await render(
      <Harness>
        <DetailProbe id="" />
      </Harness>,
    );
    expect(screen.getByTestId('detail-error').children).toContain('IncidentNotFound');
    expect(getIncidentMock).not.toHaveBeenCalled();
  });
});

describe('Caché tras mutaciones del ciclo de vida (spec 007 §7 / T6)', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    mockAuth.authenticated = true;
    mockToken.token = jwtOf({ sub: 'user-1', tenant_id: 'org-1' });
    listIncidentsMock.mockResolvedValue(PAGE_FIXTURE);
    getIncidentMock.mockResolvedValue(INCIDENT_FIXTURE);
  });

  it('Transición ÉXITO → invalida detalle (refetch) y lista (refetch)', async () => {
    transitionApiMock.mockResolvedValue({ ...INCIDENT_FIXTURE, status: 'InProgress' });
    function Flow() {
      const transition = useTransitionIncident('inc-uuid-1');
      return (
        <>
          <ListProbe />
          <DetailProbe id="inc-uuid-1" />
          <Pressable
            testID="transition-press"
            onPress={() => {
              void transition.mutate('in-progress');
            }}
          >
            <Text>transicionar</Text>
          </Pressable>
        </>
      );
    }
    await render(
      <Harness>
        <Flow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    expect(listIncidentsMock).toHaveBeenCalledTimes(1);

    await fireEvent.press(screen.getByTestId('transition-press'));
    await waitFor(() => {
      expect(transitionApiMock).toHaveBeenCalledWith('inc-uuid-1', 'in-progress');
    });
    // Invalidación: tanto el detalle como la lista montada vuelven a la red.
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(2);
    });
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
  });

  it('Transición 409 → mutate lanza el error y AÚN ASÍ reconcilia el detalle', async () => {
    transitionApiMock.mockRejectedValue(
      new TicketingApiError({ code: 'InvalidTransition', status: 409 }),
    );
    const seen: string[] = [];
    function Flow() {
      const transition = useTransitionIncident('inc-uuid-1');
      return (
        <>
          <DetailProbe id="inc-uuid-1" />
          <Pressable
            testID="transition-press"
            onPress={() => {
              transition
                .mutate('closed')
                .then(() => seen.push('ok'))
                .catch((cause: unknown) => {
                  seen.push(cause instanceof TicketingApiError ? cause.code : 'otro');
                });
            }}
          >
            <Text>transicionar</Text>
          </Pressable>
        </>
      );
    }
    await render(
      <Harness>
        <Flow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    await fireEvent.press(screen.getByTestId('transition-press'));
    await waitFor(() => {
      expect(seen).toEqual(['InvalidTransition']);
    });
    // El conflicto implica estado divergente: el detalle se re-carga (2ª vez).
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(2);
    });
  });

  it('Asignación auto ÉXITO → invalida detalle y lista', async () => {
    assignApiMock.mockResolvedValue({ ...INCIDENT_FIXTURE, 'assigned-to': 'agent-1' });
    function Flow() {
      const assign = useAssignIncident('inc-uuid-1');
      return (
        <>
          <ListProbe />
          <DetailProbe id="inc-uuid-1" />
          <Pressable
            testID="assign-press"
            onPress={() => {
              void assign.mutate({ mode: 'auto' });
            }}
          >
            <Text>asignar</Text>
          </Pressable>
        </>
      );
    }
    await render(
      <Harness>
        <Flow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    await fireEvent.press(screen.getByTestId('assign-press'));
    await waitFor(() => {
      expect(assignApiMock).toHaveBeenCalledWith('inc-uuid-1', { mode: 'auto' });
    });
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(2);
    });
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
  });

  it('Comentario ÉXITO → invalida detalle (refetch con la conversación actualizada)', async () => {
    addCommentApiMock.mockResolvedValue({ id: 'c1', 'incident-id': 'inc-uuid-1' });
    function Flow() {
      const comment = useAddIncidentComment('inc-uuid-1');
      return (
        <>
          <DetailProbe id="inc-uuid-1" />
          <Pressable
            testID="comment-press"
            onPress={() => {
              void comment.mutate({ body: 'hola', isInternal: false });
            }}
          >
            <Text>comentar</Text>
          </Pressable>
        </>
      );
    }
    await render(
      <Harness>
        <Flow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    await fireEvent.press(screen.getByTestId('comment-press'));
    await waitFor(() => {
      expect(addCommentApiMock).toHaveBeenCalledWith('inc-uuid-1', {
        body: 'hola',
        isInternal: false,
      });
    });
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(2);
    });
  });
});

describe('Caché tras subir adjuntos (spec 008 §7 / T6)', () => {
  const UPLOAD_INPUT = {
    fileName: 'informe.pdf',
    contentType: 'application/pdf',
    bytes: new Uint8Array([1, 2, 3]),
  };

  beforeEach(() => {
    jest.clearAllMocks();
    mockAuth.authenticated = true;
    mockToken.token = jwtOf({ sub: 'user-1', tenant_id: 'org-1' });
    listIncidentsMock.mockResolvedValue(PAGE_FIXTURE);
    getIncidentMock.mockResolvedValue(INCIDENT_FIXTURE);
  });

  function UploadFlow() {
    const upload = useUploadIncidentAttachment('inc-uuid-1');
    return (
      <>
        <ListProbe />
        <DetailProbe id="inc-uuid-1" />
        <Pressable
          testID="upload-press"
          onPress={() => {
            void upload.mutate(UPLOAD_INPUT).catch(() => undefined);
          }}
        >
          <Text>subir</Text>
        </Pressable>
      </>
    );
  }

  it('Subida ÉXITO → invalida detalle y lista (la fuente del listado es el GET refrescado, D4)', async () => {
    uploadApiMock.mockResolvedValue({
      attachment: { id: 'att-1', 'file-name': 'informe.pdf' },
      attachmentId: 'att-1',
    });
    await render(
      <Harness>
        <UploadFlow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    expect(listIncidentsMock).toHaveBeenCalledTimes(1);

    await fireEvent.press(screen.getByTestId('upload-press'));
    await waitFor(() => {
      expect(uploadApiMock).toHaveBeenCalledWith('inc-uuid-1', UPLOAD_INPUT);
    });
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(2);
    });
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
  });

  it('Subada 409 (Closed bajo nuestros pies, D2) → propaga el error y AÚN ASÍ reconcilia', async () => {
    uploadApiMock.mockRejectedValue(
      new TicketingApiError({ code: 'InvalidTransition', status: 409 }),
    );
    await render(
      <Harness>
        <UploadFlow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    await fireEvent.press(screen.getByTestId('upload-press'));
    await waitFor(() => {
      expect(uploadApiMock).toHaveBeenCalledTimes(1);
    });
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(2);
    });
    await waitFor(() => {
      expect(listIncidentsMock).toHaveBeenCalledTimes(2);
    });
  });

  it.each([
    ['Attachment.TooLarge', 413],
    ['Attachment.InvalidType', 415],
    ['Attachment.InvalidSize', 422],
    ['UploadForbidden', 403],
  ] as const)('%p (%p) NO muta el agregado → cero invalidación (cero tráfico extra)', async (code, status) => {
    uploadApiMock.mockRejectedValue(new TicketingApiError({ code, status }));
    await render(
      <Harness>
        <UploadFlow />
      </Harness>,
    );
    await waitFor(() => {
      expect(getIncidentMock).toHaveBeenCalledTimes(1);
    });
    await fireEvent.press(screen.getByTestId('upload-press'));
    await waitFor(() => {
      expect(uploadApiMock).toHaveBeenCalledTimes(1);
    });
    // Los refetchs de detalle/lista NO ocurren: solo las cargas iniciales.
    await new Promise((resolve) => {
      setTimeout(resolve, 0);
    });
    expect(getIncidentMock).toHaveBeenCalledTimes(1);
    expect(listIncidentsMock).toHaveBeenCalledTimes(1);
  });
});

describe('deriveTicketingSessionId (sub → tenant_id → session)', () => {
  it.each([
    [false, jwtOf({ sub: 'u' }), null],
    [true, null, null],
    [true, jwtOf({ sub: 'user-9', tenant_id: 'org-9' }), 'user-9'],
    [true, jwtOf({ tenant_id: 'org-9' }), 'org-9'],
    [true, jwtOf({}), 'session'],
    [true, 'esto-no-es-un-jwt', 'session'],
  ] as const)('authenticated=%p token=%p → %p', (authenticated, token, expected) => {
    expect(deriveTicketingSessionId(authenticated, token)).toBe(expected);
  });
});
