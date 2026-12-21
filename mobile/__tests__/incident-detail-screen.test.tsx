/**
 * Spec 006 T6 (detalle) + Spec 007 §7 (T6 móvil) + Spec 008 §7 (T6 adjuntos) —
 * pantalla de detalle con los hooks mockeados (patrón `login-screen.test.tsx`
 * de 004: sin red ni provider). Cubre: campos read-only, ASIGNADO (señal
 * canónica `null` del detalle), acciones de transición POR ESTADO+ROL (matriz
 * D2 para RENDER), transición éxito + 409 mapeado, comentario público/interno +
 * visibilidad, timeline render, la sección ADJUNTOS de 008 (subida éxito +
 * cancelación, errores 413/409/pre-guard mapeados a `incident.errors.*`,
 * preview D5 con toggle sin re-descarga, descarga a caché con aviso, vacío y
 * botón oculto en `Closed`) y el assert ANTI-XSS (descripción/comentarios/
 * timeline/NOMBRES de adjunto como TEXTO PLANO: sin WebView, sin HTML, sin
 * ejecución). Incluye la ruta `app/tickets/[id].tsx` (normalización defensiva
 * de params). El transfer se mockea: picker/`file://` reales son
 * `PENDING_DYNAMIC_TEST` (T7, dispositivo).
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react-native';
import React from 'react';

import {
  useAddIncidentComment,
  useAssignIncident,
  useIncidentCapabilities,
  useIncidentDetail,
  useTransitionIncident,
  useUploadIncidentAttachment,
} from '@/features/ticketing/ticketing-queries';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import { attachmentTransfer } from '@/features/ticketing/attachment-transfer';
import { IncidentDetailScreen } from '@/screens/incident-detail-screen';
import TicketDetailRoute from '../app/tickets/[id]';
import { i18n } from '@/i18n';

jest.mock('@/features/ticketing/ticketing-queries', () => ({
  useIncidentDetail: jest.fn(),
  useIncidentCapabilities: jest.fn(),
  useTransitionIncident: jest.fn(),
  useAssignIncident: jest.fn(),
  useAddIncidentComment: jest.fn(),
  useUploadIncidentAttachment: jest.fn(),
}));

// Transferencia de adjuntos MOCKEADA (el picker/FileSystem reales son
// PENDING_DYNAMIC_TEST en T7): la pantalla solo conoce la interfaz. El objeto
// mock se construye DENTRO de la factory: `jest.mock` se eleva sobre los
// `require` que generan los imports, y una factory que referencie una variable
// declarada después del bloque de imports se ejecuta en TDZ/`undefined` (la
// pantalla terminaba usando un transfer muerto: el error caía a
// `incident.errors.Unknown`). La referencia a los `jest.fn()` se toma DESPUÉS
// de los imports (`import.mocked` canónico): el registry de jest devuelve la
// misma instancia mockeada al barrel `@/features/ticketing` y a esta ruta.
jest.mock('@/features/ticketing/attachment-transfer', () => ({
  attachmentTransfer: {
    pickAttachment: jest.fn(),
    saveToCache: jest.fn(),
  },
  createAttachmentTransfer: jest.fn(),
}));

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn() };
const mockParams: { current: Record<string, string | string[]> } = { current: {} };
jest.mock('expo-router', () => ({
  useRouter: () => mockRouter,
  useLocalSearchParams: () => mockParams.current,
}));

jest.setTimeout(30000);

const detailMock = useIncidentDetail as jest.MockedFunction<typeof useIncidentDetail>;
const capsMock = useIncidentCapabilities as jest.MockedFunction<typeof useIncidentCapabilities>;
const transitionMock = useTransitionIncident as jest.MockedFunction<typeof useTransitionIncident>;
const assignMock = useAssignIncident as jest.MockedFunction<typeof useAssignIncident>;
const commentMock = useAddIncidentComment as jest.MockedFunction<typeof useAddIncidentComment>;
const uploadMock = useUploadIncidentAttachment as jest.MockedFunction<
  typeof useUploadIncidentAttachment
>;
// Referencia al MISMO objeto exportado por el módulo mockeado (el barrel que
// consume la pantalla resuelve la misma ruta física → mismo registry key).
const mockAttachmentTransfer = attachmentTransfer as jest.Mocked<
  Pick<typeof attachmentTransfer, 'pickAttachment' | 'saveToCache'>
>;
const pickAttachmentMock = mockAttachmentTransfer.pickAttachment;
const saveToCacheMock = mockAttachmentTransfer.saveToCache;

const MALICIOUS_DESCRIPTION =
  '<script>alert(1)</script> <img src="x" onerror="alert(2)"> **negrita** literal';

const BASE_DETAIL = {
  id: 'inc-uuid-1',
  reference: 'INC-000001',
  title: 'Impresora atascada',
  description: MALICIOUS_DESCRIPTION,
  status: 'Open',
  'category-name': 'Hardware',
  'priority-name': 'Media',
  'created-by-email': 'reporter@fixedfy.test',
  'assigned-to': null,
  'assigned-to-email': null,
  'created-at': '2026-12-16T10:00:00Z',
  'updated-at': null,
  comments: [],
  timeline: [],
  attachments: [],
};

// ── Fixtures de adjuntos (spec 008) ──────────────────────────────────────────
// Campos kebab-case EXACTOS del contrato (`AttachmentItemResponse`, fixture
// swagger T8): id cableado, nombre SANEABLE como texto, tipo canónico D3.
const ATT_PDF = {
  id: 'att-1',
  'file-name': 'informe.pdf',
  'content-type': 'application/pdf',
  'size-bytes': 2048,
  'uploaded-by-email': 'agent@fixedfy.test',
  'created-at': '2026-12-16T10:10:00Z',
};

// Nombre hostil: el `<script>` debe salir LITERAL en pantalla (D2 anti-XSS de
// 008): `<Text>` no interpreta HTML. Con tipo PDF no es previsualizable (D5).
const ATT_XSS = {
  id: 'att-xss',
  'file-name': '<script>alert(1)</script>',
  'content-type': 'application/pdf',
  'size-bytes': 512,
  'uploaded-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:11:00Z',
};

// PNG: único tipo del trío con botón preview (imagen segura D5).
const ATT_PNG = {
  id: 'att-2',
  'file-name': 'captura.png',
  'content-type': 'image/png',
  'size-bytes': 1024,
  'uploaded-by-email': 'agent@fixedfy.test',
  'created-at': '2026-12-16T10:12:00Z',
};

function successState(data: Record<string, unknown>) {
  return { status: 'success' as const, data, error: null, refreshing: false, refetch: jest.fn() };
}

function agentCaps() {
  return { role: 'Agent' as const, canAssign: true, canCommentInternal: true };
}

function reporterCaps() {
  return { role: 'Reporter' as const, canAssign: false, canCommentInternal: false };
}

/** Configura los hooks de mutación con un `mutate` compartido. */
function wireMutations(mutate: jest.Mock) {
  transitionMock.mockReturnValue({ pending: false, mutate });
  assignMock.mockReturnValue({ pending: false, mutate });
  commentMock.mockReturnValue({ pending: false, mutate });
  uploadMock.mockReturnValue({ pending: false, mutate });
}

/** Defaults del transfer mock (cancelación + guardado trivial). */
function wireTransferDefaults(): void {
  pickAttachmentMock.mockResolvedValue(null);
  saveToCacheMock.mockResolvedValue({
    uri: 'file:///private/cache/att-1--informe.pdf',
    fileName: 'att-1--informe.pdf',
    byteLength: 2048,
  });
}

/**
 * Patrón PROBADOS en 006 (`incident-create-screen.test.tsx`): `await` sobre cada
 * `fireEvent` (cubre el act() de RTL y no deja continuaciones que contaminen el
 * render siguiente) y `waitFor`/`findBy` para lo asíncrono.
 */
async function typeComment(text: string): Promise<void> {
  await fireEvent.changeText(screen.getByTestId('comment-input'), text);
}

describe('IncidentDetailScreen (spec 006 US-3 + 007 §7)', () => {
  const originalLng = i18n.language;

  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    detailMock.mockReturnValue(successState(BASE_DETAIL));
    capsMock.mockReturnValue(agentCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('RenderCampos_completos + asignado null → «Sin asignar» (señal canónica)', async () => {
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" onBack={jest.fn()} />);
    expect(screen.getByTestId('incident-title').children.join('')).toBe('Impresora atascada');
    expect(screen.getByTestId('incident-reference').children.join('')).toBe('INC-000001');
    expect(screen.getByTestId('incident-status').children.join('')).toBe('Abierta');
    expect(screen.getByTestId('incident-reporter').children.join('')).toBe('reporter@fixedfy.test');
    expect(screen.getByTestId('incident-created').children.join('')).toBe('2026-12-16 10:00 UTC');
    expect(screen.getByTestId('incident-assignee').children.join('')).toBe('Sin asignar');
  });

  it('Asignado_presente → email del asignado (detalle)', async () => {
    detailMock.mockReturnValue(
      successState({
        ...BASE_DETAIL,
        status: 'InProgress',
        'assigned-to': 'agent-1',
        'assigned-to-email': 'agent@fixedfy.test',
      }),
    );
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('incident-status').children.join('')).toBe('En curso');
    expect(screen.getByTestId('incident-assignee').children.join('')).toBe('agent@fixedfy.test');
    // En InProgress la única arista (Resolver) es de operador: visible para Agent.
    expect(screen.getByTestId('transition-resolve')).toBeTruthy();
  });

  it('AntiXSS_DescripcionMaliciosa_seMuestraComoTextoLiteral (sin WebView, sin HTML)', async () => {
    const tree = await render(<IncidentDetailScreen incidentId="inc-uuid-1" onBack={jest.fn()} />);
    expect(screen.getByText(MALICIOUS_DESCRIPTION)).toBeTruthy();
    expect(screen.getAllByTestId('incident-description')).toHaveLength(1);
    const serialized = JSON.stringify(tree.toJSON());
    expect(serialized).not.toMatch(/webview/i);
    expect(serialized).not.toMatch(/"script"/i);
    expect(serialized).toContain('<script>alert(1)</script>');
  });

  it('JustCreated → banner desechable (una sola vez por visita)', async () => {
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" justCreated />);
    const banner = screen.getByTestId('incident-created-banner');
    expect(within(banner).getByText('Incidencia creada correctamente.')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incident-created-dismiss'));
    expect(screen.queryByTestId('incident-created-banner')).toBeNull();
  });

  it('404IncidentNotFound → mensaje uniforme + volver', async () => {
    detailMock.mockReturnValue({
      status: 'error',
      data: null,
      error: new TicketingApiError({ code: 'IncidentNotFound', status: 404 }),
      refreshing: false,
      refetch: jest.fn(),
    });
    const onBack = jest.fn();
    await render(<IncidentDetailScreen incidentId="robo" onBack={onBack} />);
    expect(screen.getByText('La incidencia no existe o ya no está disponible.')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incident-detail-back'));
    expect(onBack).toHaveBeenCalledTimes(1);
  });

  it('Loading → indicador, sin campos', async () => {
    detailMock.mockReturnValue({
      status: 'loading',
      data: null,
      error: null,
      refreshing: false,
      refetch: jest.fn(),
    });
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('incident-detail-loading')).toBeTruthy();
    expect(screen.queryByTestId('incident-title')).toBeNull();
  });
});

describe('Acciones por estado y rol (matriz D2, RENDER) — spec 007 US-1', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
  });

  it('Agent + Open → solo «Iniciar trabajo» (arista de operador visible)', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Open' }));
    capsMock.mockReturnValue(agentCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.queryByTestId('transition-start')).toBeTruthy();
    expect(screen.queryByTestId('transition-resolve')).toBeNull();
  });

  it('Reporter + Open → NINGUNA arista de operador ni asignación (D2 render)', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Open' }));
    capsMock.mockReturnValue(reporterCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.queryByTestId('transition-start')).toBeNull();
    expect(screen.queryByTestId('assign-auto')).toBeNull();
  });

  it('Reporter + Resolved → Cerrar y Reabrir visibles (confirmación de cierre/reapertura)', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Resolved' }));
    capsMock.mockReturnValue(reporterCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('transition-close')).toBeTruthy();
    expect(screen.getByTestId('transition-reopen')).toBeTruthy();
  });

  it('Closed → terminal: sin aristas ni compositor de comentario (D8); asignar oculto', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Closed' }));
    capsMock.mockReturnValue(agentCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.queryByTestId('transition-start')).toBeNull();
    expect(screen.queryByTestId('transition-resolve')).toBeNull();
    expect(screen.queryByTestId('transition-close')).toBeNull();
    expect(screen.queryByTestId('transition-reopen')).toBeNull();
    expect(screen.queryByTestId('comment-submit')).toBeNull();
  });
});

describe('Transición: éxito + confirmación + 409 mapeado — spec 007 US-1', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Open' }));
    capsMock.mockReturnValue(agentCaps());
  });

  it('Pulsa acción → confirmación inline → mutate({to:"in-progress"}) (target kebab)', async () => {
    const mutate = jest.fn().mockResolvedValue({ status: 'InProgress' });
    wireMutations(mutate);
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    // La acción NO muta directo: pide confirmación.
    await fireEvent.press(screen.getByTestId('transition-start'));
    expect(mutate).not.toHaveBeenCalled();
    expect(screen.getByTestId('action-confirm')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('action-confirm-yes'));
    await waitFor(() => {
      expect(mutate).toHaveBeenCalledWith('in-progress');
    });
    // El cierre del diálogo es SÍNCRONO (setPendingAction(null) al iniciar la acción).
    expect(screen.queryByTestId('action-confirm')).toBeNull();
  });

  it('Cancelar confirmación → no muta', async () => {
    const mutate = jest.fn().mockResolvedValue({});
    wireMutations(mutate);
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('transition-start'));
    await fireEvent.press(screen.getByTestId('action-confirm-no'));
    expect(mutate).not.toHaveBeenCalled();
    expect(screen.queryByTestId('action-confirm')).toBeNull();
  });

  it('409 InvalidTransition → banner con mensaje i18n por código (no crudo)', async () => {
    const mutate = jest
      .fn()
      .mockRejectedValue(new TicketingApiError({ code: 'InvalidTransition', status: 409 }));
    wireMutations(mutate);
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('transition-start'));
    await fireEvent.press(screen.getByTestId('action-confirm-yes'));
    const alert = await screen.findByTestId('action-error');
    expect(
      within(alert).getByText('Ese cambio de estado no es válido para la incidencia.'),
    ).toBeTruthy();
  });
});

describe('Comentarios: público/interno + visibilidad + anti-XSS — spec 007 US-3', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    capsMock.mockReturnValue(agentCaps());
  });

  it('Render listado público/interno con badge y autor; el body es TEXTO PLANO', async () => {
    detailMock.mockReturnValue(
      successState({
        ...BASE_DETAIL,
        status: 'InProgress',
        comments: [
          {
            id: 'c1',
            'author-email': 'reporter@fixedfy.test',
            body: 'Cliente sin **markdown** interpretado',
            'is-internal': false,
            'created-at': '2026-12-16T10:06:00Z',
          },
          {
            id: 'c2',
            'author-email': 'agent@fixedfy.test',
            body: '<script>interna</script>',
            'is-internal': true,
            'created-at': '2026-12-16T10:07:00Z',
          },
        ],
      }),
    );
    wireMutations(jest.fn().mockResolvedValue({}));
    const tree = await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('comment-body-0').children.join('')).toBe(
      'Cliente sin **markdown** interpretado',
    );
    expect(screen.getByTestId('comment-body-1').children.join('')).toBe('<script>interna</script>');
    // Badge «Interno» solo en el interno.
    expect(screen.queryByTestId('comment-internal-badge-0')).toBeNull();
    expect(screen.getByTestId('comment-internal-badge-1').children.join('')).toBe('Interno');
    // Anti-XSS: el payload sigue literal y no hay WebView en el árbol.
    const serialized = JSON.stringify(tree.toJSON());
    expect(serialized).toContain('<script>interna</script>');
    expect(serialized).not.toMatch(/webview/i);
  });

  it('Reporter (sin CommentInternal) NO ve el toggle interno; envía público', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Open' }));
    capsMock.mockReturnValue(reporterCaps());
    const mutate = jest.fn().mockResolvedValue({});
    wireMutations(mutate);
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.queryByTestId('comment-internal-toggle')).toBeNull();
    await typeComment('comentario del reporter');
    await fireEvent.press(screen.getByTestId('comment-submit'));
    await waitFor(() => {
      expect(mutate).toHaveBeenCalledWith({ body: 'comentario del reporter', isInternal: false });
    });
  });

  it('Agent marca interno → mutate isInternal:true', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Open' }));
    capsMock.mockReturnValue(agentCaps());
    const mutate = jest.fn().mockResolvedValue({});
    wireMutations(mutate);
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await typeComment('nota interna');
    await fireEvent.press(screen.getByTestId('comment-internal-toggle'));
    await fireEvent.press(screen.getByTestId('comment-submit'));
    await waitFor(() => {
      expect(mutate).toHaveBeenCalledWith({ body: 'nota interna', isInternal: true });
    });
  });

  it('Validación zod: vacío → clave i18n sin tocar la API', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, status: 'Open' }));
    capsMock.mockReturnValue(agentCaps());
    const mutate = jest.fn().mockResolvedValue({});
    wireMutations(mutate);
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await typeComment('   ');
    await fireEvent.press(screen.getByTestId('comment-submit'));
    expect(mutate).not.toHaveBeenCalled();
    const errorNode = await screen.findByTestId('comment-error');
    expect(errorNode.children.join('')).toBe('El comentario no puede estar vacío.');
  });
});

describe('Timeline read-only (D4) — spec 007 US-4', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    capsMock.mockReturnValue(agentCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
  });

  it('Render entradas (fecha UTC + etiqueta acción + actor + summary) como texto plano', async () => {
    detailMock.mockReturnValue(
      successState({
        ...BASE_DETAIL,
        timeline: [
          {
            at: '2026-12-16T10:05:00Z',
            action: 'IncidentStateChanged',
            'actor-email': 'agent@fixedfy.test',
            summary: 'Estado: de Open a InProgress',
          },
          {
            at: '2026-12-16T10:00:00Z',
            action: 'IncidentCreated',
            'actor-email': 'reporter@fixedfy.test',
            summary: 'Incidencia creada',
          },
        ],
      }),
    );
    const tree = await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    const meta0 = screen.getByTestId('timeline-meta-0').children.join('');
    expect(meta0).toContain('2026-12-16 10:05 UTC');
    expect(meta0).toContain('Cambio de estado'); // t(timeline.action.IncidentStateChanged)
    expect(meta0).toContain('agent@fixedfy.test');
    expect(screen.getByTestId('timeline-summary-0').children.join('')).toBe(
      'Estado: de Open a InProgress',
    );
    expect(screen.getByTestId('timeline-summary-1').children.join('')).toBe('Incidencia creada');
    expect(JSON.stringify(tree.toJSON())).not.toMatch(/webview/i);
  });

  it('Acción desconocida → etiqueta «Evento» (fallback, nunca crudo)', async () => {
    detailMock.mockReturnValue(
      successState({
        ...BASE_DETAIL,
        timeline: [{ at: '2026-12-16T10:05:00Z', action: 'Weird', 'actor-email': '', summary: 'x' }],
      }),
    );
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('timeline-meta-0').children.join('')).toContain('Evento');
  });
});

describe('Adjuntos (spec 008 §7/T6): subida, preview, descarga y anti-XSS', () => {
  const UPLOAD_INPUT = {
    fileName: 'informe.pdf',
    contentType: 'application/pdf',
    sourceUri: 'content://docs/provider/informe.pdf',
  };

  /** Silencio el mutator de subida con su propio mock (el resto, compartidos). */
  function wireUpload(mutate: jest.Mock): void {
    uploadMock.mockReturnValue({ pending: false, mutate });
  }

  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    capsMock.mockReturnValue(agentCaps());
    detailMock.mockReturnValue(successState(BASE_DETAIL));
    wireMutations(jest.fn().mockResolvedValue({}));
    wireTransferDefaults();
  });

  it('Sección presente: heading «Adjuntos», Open ofrece subir, vacío → attachments-empty', async () => {
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    const section = screen.getByTestId('attachments-section');
    expect(within(section).getByText('Adjuntos')).toBeTruthy();
    expect(within(section).getByText('Adjuntar fichero')).toBeTruthy();
    expect(screen.getByTestId('attachments-empty').children.join('')).toBe(
      'Todavía no hay adjuntos.',
    );
    expect(screen.queryByTestId('attachment-name-0')).toBeNull();
  });

  it('Closed → botón de subida OCULTO (409 seguro, D2) pero el listado sigue visible', async () => {
    detailMock.mockReturnValue(
      successState({ ...BASE_DETAIL, status: 'Closed', attachments: [ATT_PDF] }),
    );
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.queryByTestId('attachment-add')).toBeNull();
    expect(screen.getByTestId('attachment-name-0').children.join('')).toBe('informe.pdf');
    expect(screen.getByTestId('attachment-download-0')).toBeTruthy();
  });

  it('Fila renderizada: nombre + meta (tamaño/tipo canónicos) + autor; sin preview en PDF (D5)', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, attachments: [ATT_PDF] }));
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('attachment-name-0').children.join('')).toBe('informe.pdf');
    expect(screen.getByTestId('attachment-meta-0').children.join('')).toBe(
      'Tamaño: 2 KB · Tipo: application/pdf',
    );
    expect(screen.getByTestId('attachment-by-0').children.join('')).toBe(
      'Subido por: agent@fixedfy.test',
    );
    // D5: previsualización SOLO para imágenes seguras; el PDF solo se descarga.
    expect(screen.queryByTestId('attachment-preview-0')).toBeNull();
    expect(screen.queryByTestId('attachments-empty')).toBeNull();
  });

  it('AntiXSS_NombreAdjunto_sePintaComoTextoPlano (sin WebView, sin HTML interpretado)', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, attachments: [ATT_XSS] }));
    const tree = await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('attachment-name-0').children.join('')).toBe(
      '<script>alert(1)</script>',
    );
    const serialized = JSON.stringify(tree.toJSON());
    expect(serialized).toContain('<script>alert(1)</script>');
    expect(serialized).not.toMatch(/webview/i);
    expect(serialized).not.toMatch(/"script"/i);
  });

  it('SubidaÉxito → mutate con la entrada del picker y listado refrescado (invalidación → GET)', async () => {
    const uploadMutate = jest.fn().mockResolvedValue(ATT_PDF);
    wireUpload(uploadMutate);
    pickAttachmentMock.mockResolvedValue(UPLOAD_INPUT);
    const tree = await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('attachment-add'));
    await waitFor(() => {
      expect(uploadMutate).toHaveBeenCalledWith(UPLOAD_INPUT);
    });
    expect(screen.queryByTestId('attachment-error')).toBeNull();
    // El refresco del listado lo provoca la invalidación del hook (probada en
    // `ticketing-queries.test.tsx`); aquí se simula el GET siguiente: el detalle
    // vuelve con el adjunto y la pantalla lo pinta (la pantalla NUNCA siembra).
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, attachments: [ATT_PDF] }));
    await tree.rerender(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.queryByTestId('attachments-empty')).toBeNull();
    expect(screen.getByTestId('attachment-name-0').children.join('')).toBe('informe.pdf');
  });

  it('Cancelación del picker → null: ni tráfico, ni mensaje, ni cambios', async () => {
    const uploadMutate = jest.fn();
    wireUpload(uploadMutate);
    pickAttachmentMock.mockResolvedValue(null); // wireTransferDefaults: cancelado
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('attachment-add'));
    await waitFor(() => {
      expect(pickAttachmentMock).toHaveBeenCalledTimes(1);
    });
    expect(uploadMutate).not.toHaveBeenCalled();
    expect(screen.queryByTestId('attachment-error')).toBeNull();
    expect(screen.getByTestId('attachments-empty')).toBeTruthy();
  });

  it.each([
    [413, 'Attachment.TooLarge', 'El fichero supera el límite de 10 MB.'],
    [409, 'InvalidTransition', 'Ese cambio de estado no es válido para la incidencia.'],
  ] as const)(
    'error %p backend (%p) → attachment-error con t(incident.errors.*) y nada cambia',
    async (status, code, expectedMessage) => {
      const uploadMutate = jest
        .fn()
        .mockRejectedValue(new TicketingApiError({ code, status }));
      wireUpload(uploadMutate);
      pickAttachmentMock.mockResolvedValue(UPLOAD_INPUT);
      await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
      await fireEvent.press(screen.getByTestId('attachment-add'));
      const alert = await screen.findByTestId('attachment-error');
      expect(within(alert).getByText(expectedMessage)).toBeTruthy();
      // Sin oráculo de estado en cliente: el listado sigue intacto, sin aviso.
      expect(screen.getByTestId('attachments-empty')).toBeTruthy();
      expect(screen.queryByTestId('attachment-saved')).toBeNull();
    },
  );

  it('Pre-guard local del transfer (Attachment.InvalidType, status 0) → i18n sin subir nada', async () => {
    const uploadMutate = jest.fn();
    wireUpload(uploadMutate);
    pickAttachmentMock.mockRejectedValue(
      new TicketingApiError({ code: 'Attachment.InvalidType', status: 0 }),
    );
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('attachment-add'));
    const alert = await screen.findByTestId('attachment-error');
    expect(within(alert).getByText('Ese tipo de fichero no está permitido.')).toBeTruthy();
    expect(uploadMutate).not.toHaveBeenCalled();
  });

  it('Descarga → saveToCache por attachmentId y aviso attachment-saved (nombre cacheado)', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, attachments: [ATT_PDF] }));
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('attachment-download-0'));
    await waitFor(() => {
      expect(saveToCacheMock).toHaveBeenCalledWith('inc-uuid-1', ATT_PDF);
    });
    const notice = await screen.findByTestId('attachment-saved');
    expect(within(notice).getByText('Guardado en la caché de la app: att-1--informe.pdf.')).toBeTruthy();
    expect(screen.queryByTestId('attachment-error')).toBeNull();
    // El guardado no es subida: el listado no cambia de tamaño ni de contenido.
    expect(screen.getAllByTestId('attachment-name-0')).toHaveLength(1);
  });

  it('Preview imagen (D5): toggle abre <Image file:// privado> y cerrar NO re-descarga', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, attachments: [ATT_PNG] }));
    saveToCacheMock.mockResolvedValue({
      uri: 'file:///private/cache/att-2--captura.png',
      fileName: 'att-2--captura.png',
      byteLength: 1024,
    });
    const tree = await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('attachment-preview-0')).toBeTruthy();
    expect(screen.queryByTestId('preview-image-0')).toBeNull();
    // Abrir: descarga autenticada → caché privada → `<Image source={{uri}}>` .
    await fireEvent.press(screen.getByTestId('attachment-preview-0'));
    const image = await screen.findByTestId('preview-image-0');
    expect(image).toBeTruthy();
    expect(JSON.stringify(tree.toJSON())).toContain('file:///private/cache/att-2--captura.png');
    expect(saveToCacheMock).toHaveBeenCalledTimes(1);
    // Cerrar (mismo botón, etiqueta «Ocultar»): toggle SÍNCRONO, cero red extra.
    await fireEvent.press(screen.getByTestId('attachment-preview-0'));
    expect(screen.queryByTestId('preview-image-0')).toBeNull();
    expect(saveToCacheMock).toHaveBeenCalledTimes(1);
    // Preview = guardado en caché (mismo camino): también avisa, sin WebView.
    expect(JSON.stringify(tree.toJSON())).not.toMatch(/webview/i);
  });

  it('Fallo de descarga (404 uniforme) → attachment-error traducido, sin aviso de guardado', async () => {
    detailMock.mockReturnValue(successState({ ...BASE_DETAIL, attachments: [ATT_PDF] }));
    saveToCacheMock.mockRejectedValue(
      new TicketingApiError({ code: 'IncidentNotFound', status: 404 }),
    );
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    await fireEvent.press(screen.getByTestId('attachment-download-0'));
    const alert = await screen.findByTestId('attachment-error');
    expect(within(alert).getByText('La incidencia no existe o ya no está disponible.')).toBeTruthy();
    expect(screen.queryByTestId('attachment-saved')).toBeNull();
  });
});

describe('Ruta /tickets/[id] — normalización de params', () => {
  beforeEach(async () => {
    jest.clearAllMocks();
    await i18n.changeLanguage('es');
    detailMock.mockReturnValue(successState(BASE_DETAIL));
    capsMock.mockReturnValue(agentCaps());
    wireMutations(jest.fn().mockResolvedValue({}));
  });

  it('Params string → id y created=1 propagados', async () => {
    mockParams.current = { id: 'inc-uuid-1', created: '1' };
    await render(<TicketDetailRoute />);
    expect(screen.getByTestId('incident-created-banner')).toBeTruthy();
    expect(detailMock).toHaveBeenCalledWith('inc-uuid-1');
  });

  it('Params duplicados (array) → primer valor (defensivo)', async () => {
    mockParams.current = { id: ['primero', 'segundo'] };
    await render(<TicketDetailRoute />);
    expect(detailMock).toHaveBeenCalledWith('primero');
    expect(screen.queryByTestId('incident-created-banner')).toBeNull();
  });

  it('Sin param id → el hook degrada a 404 uniforme (se prueba en el hook)', async () => {
    mockParams.current = {};
    detailMock.mockReturnValue({
      status: 'error',
      data: null,
      error: new TicketingApiError({ code: 'IncidentNotFound', status: 404 }),
      refreshing: false,
      refetch: jest.fn(),
    });
    await render(<TicketDetailRoute />);
    expect(detailMock).toHaveBeenCalledWith('');
    expect(screen.getByText('La incidencia no existe o ya no está disponible.')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incident-detail-return'));
    expect(mockRouter.back).toHaveBeenCalledTimes(1);
  });
});
