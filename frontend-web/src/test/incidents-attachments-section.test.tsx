import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import i18n from '../i18n';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import {
  incidentsApi,
  type IncidentAttachmentItem,
  type IncidentDetail,
} from '../features/incidents/api/incidents-api';
import { useOperatorDenialStore } from '../features/incidents/lib/incident-capabilities';
import { usersApi } from '../features/users/api/users-api';
import { IncidentDetailPage } from '../features/incidents/pages/IncidentDetailPage';

/**
 * Sección «Adjuntos» del detalle (spec 008 §6, US-1…US-3, tarea T5 web):
 * - Listado canónico del detalle en el orden DESC de entrega, con nombre/tipo/
 *   tamaño legible/fecha/autor como TEXTO PLANO (anti-XSS: un `<script>` en el
 *   file-name se pinta literal; `storageKey` no existe en el contrato ni en el
 *   DOM — Enmienda 1).
 * - Subida solo cuando la UI puede comentar (capacidades 007 asentadas) y el
 *   estado ≠ Closed (D2); 413/415/422/403-cuota/403-permiso/409/NetworkError
 *   traducidos por código bajo `incident.attachment.*` (raíz `incident.errors.*`
 *   para los compartidos) en región `role="alert"` + `aria-live`.
 * - Preview SOLO de imágenes seguras D5 vía fetch autenticado por attachmentId
 *   (blob → object-URL con revoke al desmontar); el resto se descarga por
 *   `<a download>`.
 * - Tras subir se invalida SOLO el detalle (`['incident', sessionId, id]`).
 *
 * Harness idéntico al de ciclo de vida 007 (mocks de `incidents-api` + sondeo
 * de capacidades por `users-api`).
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
const uploadMock = vi.mocked(incidentsApi.uploadIncidentAttachment);
const downloadMock = vi.mocked(incidentsApi.downloadIncidentAttachment);
const listUsersMock = vi.mocked(usersApi.listUsers);

const INC = 'aaaaaaaa-0000-0000-0000-000000000001';

const PNG_ITEM: IncidentAttachmentItem = {
  id: 'att-png',
  'file-name': 'captura.png',
  'content-type': 'image/png',
  'size-bytes': 1_500_000,
  'uploaded-by': 'usr-agent',
  'uploaded-by-email': 'agent@fixedfy.test',
  'created-at': '2026-12-16T10:10:00Z',
};

const PDF_ITEM: IncidentAttachmentItem = {
  id: 'att-pdf',
  'file-name': 'informe-junio.pdf',
  'content-type': 'application/pdf',
  'size-bytes': 2048,
  'uploaded-by': 'usr-reporter',
  'uploaded-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:07:00Z',
};

const UPLOAD_BODY = {
  id: 'att-new',
  'incident-id': INC,
  'file-name': 'nuevo.csv',
  'content-type': 'text/csv',
  'size-bytes': 12,
  'uploaded-by': 'usr-reporter',
  'uploaded-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:12:00Z',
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

function asAdmin(): void {
  listUsersMock.mockResolvedValue({ items: [], totalCount: 0 });
}

function esMediumDateTime(iso: string): string {
  return new Intl.DateTimeFormat('es', { dateStyle: 'medium', timeStyle: 'short' }).format(
    new Date(iso),
  );
}

function newPdfFile(): File {
  return new File(['%PDF-1.4 test'], 'informe-junio.pdf', { type: 'application/pdf' });
}

function selectFile(file: File): void {
  const input = screen.getByLabelText('Fichero a adjuntar');
  fireEvent.change(input, { target: { files: [file] } });
}

beforeEach(() => {
  getMock.mockReset();
  uploadMock.mockReset();
  downloadMock.mockReset();
  listUsersMock.mockReset();
  asAdmin();
  getMock.mockResolvedValue(detailFixture());
  // La descarga fallida por defecto deja la UI fail-closed (preview con su
  // mensaje) sin reventar efectos no cubiertos por el test.
  downloadMock.mockRejectedValue(new AuthApiError({ code: 'IncidentNotFound', status: 404 }));
  useOperatorDenialStore.setState({ sessionId: null, denied: false });
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-inc-attachments',
    passwordChangeRequired: false,
    twoFactorRequired: false,
  });
});

describe('listado canónico del detalle (US-3)', () => {
  it('pinta los adjuntos en el orden DESC de entrega con nombre, tipo, tamaño legible, fecha y autor', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PNG_ITEM, PDF_ITEM] }));
    const { container } = renderPage();

    const section = await screen.findByTestId('incident-attachments');
    const rows = Array.from(container.querySelectorAll('li.incident-attachment'));
    expect(rows).toHaveLength(2);
    // Orden de entrega del backend respetado (DESC): no se reordena (patrón 005/007).
    expect(rows[0]).toHaveAttribute('data-testid', 'incident-attachment-att-png');
    expect(rows[1]).toHaveAttribute('data-testid', 'incident-attachment-att-pdf');

    const pdfRow = within(section).getByTestId('incident-attachment-att-pdf');
    expect(within(pdfRow).getByTestId('incident-attachment-att-pdf-name')).toHaveTextContent(
      'informe-junio.pdf',
    );
    expect(pdfRow).toHaveTextContent('application/pdf');
    expect(pdfRow).toHaveTextContent('2 KB');
    expect(pdfRow).toHaveTextContent(esMediumDateTime('2026-12-16T10:07:00Z'));
    expect(pdfRow).toHaveTextContent('reporter@fixedfy.test');

    const pngRow = within(section).getByTestId('incident-attachment-att-png');
    expect(within(pngRow).getByTestId('incident-attachment-att-png-name')).toHaveTextContent(
      'captura.png',
    );
    expect(pngRow).toHaveTextContent('1,4 MB');
    expect(pngRow).toHaveTextContent(esMediumDateTime('2026-12-16T10:10:00Z'));
    expect(pngRow).toHaveTextContent('agent@fixedfy.test');
  });

  it('el tamaño viaja legible y localizado (1.500.000 B → «1,4 MB») y sin datos el fallback traducido', async () => {
    getMock.mockResolvedValue(
      detailFixture({
        attachments: [
          { ...PDF_ITEM, id: 'att-hueco', 'file-name': undefined, 'content-type': undefined, 'size-bytes': undefined, 'uploaded-by-email': undefined, 'created-at': undefined },
        ],
      }),
    );
    renderPage();
    const row = await screen.findByTestId('incident-attachment-att-hueco');
    expect(within(row).getByTestId('incident-attachment-att-hueco-name')).toHaveTextContent(
      'Fichero sin nombre',
    );
    expect(row).toHaveTextContent('Tipo desconocido');
    expect(row).toHaveTextContent('Tamaño desconocido');
    expect(row).toHaveTextContent('Fecha desconocida');
    expect(row).toHaveTextContent('Subidor desconocido');
  });

  it('lista vacía: mensaje traducido (no lista vacía muda)', async () => {
    renderPage();
    const section = await screen.findByTestId('incident-attachments');
    expect(within(section).getByText('Todavía no hay adjuntos en esta incidencia.')).toBeInTheDocument();
  });

  it('ANTI-XSS: un file-name con <script> se pinta LITERAL (cero nodos script/img inyectados)', async () => {
    const payload = '<script>alert(1)</script> <img src=x onerror="alert(2)">.pdf';
    getMock.mockResolvedValue(
      detailFixture({ attachments: [{ ...PDF_ITEM, id: 'att-xss', 'file-name': payload }] }),
    );
    const alertSpy = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
    const { container } = renderPage();

    const name = await screen.findByTestId('incident-attachment-att-xss-name');
    expect(name).toHaveTextContent(payload);
    expect(name.innerHTML).toContain('&lt;script&gt;');
    expect(container.querySelector('script')).toBeNull();
    // El `<img>` del payload NO crea un nodo img (la única imagen posible sería
    // un preview de content-type seguro, y esto es application/pdf).
    expect(container.querySelector('img')).toBeNull();
    expect(alertSpy).not.toHaveBeenCalled();
  });

  it('sin storageKey ni ruta física en el DOM (Enmienda 1), aunque el objeto traiga claves de más', async () => {
    getMock.mockResolvedValue(
      detailFixture({
        attachments: [
          {
            ...PDF_ITEM,
            storageKey: 'fixedfy-files/tenant-9/secret.pdf',
            'storage-key': 'fixedfy-files/tenant-9/secret.pdf',
          } as IncidentAttachmentItem,
        ],
      }),
    );
    const { container } = renderPage();
    await screen.findByTestId('incident-attachment-att-pdf');
    expect(container.innerHTML).not.toMatch(/storage/i);
    expect(container.textContent).not.toContain('secret.pdf');
  });
});

describe('gate de subida (D1/D2 + capacidades 007 — render condicionado)', () => {
  it('Open con capacidades asentadas: botón «Adjuntar» + input con label accesible', async () => {
    renderPage();
    const button = await screen.findByTestId('incident-attach-button');
    expect(button).toHaveTextContent('Adjuntar');
    expect(screen.getByLabelText('Fichero a adjuntar')).toBeInTheDocument();
    expect(screen.getByText('Cada fichero puede ocupar como máximo 10 MB.')).toBeInTheDocument();
  });

  it('Closed (D2): sin botón de subir; el listado sigue visible', async () => {
    getMock.mockResolvedValue(detailFixture({ status: 'Closed', attachments: [PDF_ITEM] }));
    renderPage();
    await screen.findByTestId('incident-attachment-att-pdf');
    expect(screen.queryByTestId('incident-attach-button')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Fichero a adjuntar')).not.toBeInTheDocument();
  });

  it('sondeo de capacidades pendiente: fail-closed de render (sin affordance mutante)', async () => {
    listUsersMock.mockReturnValue(new Promise(() => undefined));
    renderPage();
    await screen.findByTestId('incident-attachments');
    expect(screen.queryByTestId('incident-attach-button')).not.toBeInTheDocument();
  });
});

describe('subida (US-1): éxito, invalidación y errores mapeados', () => {
  it('201: llama uploadIncidentAttachment(id, file), invalida solo el detalle y muestra el adjunto releído', async () => {
    uploadMock.mockResolvedValue(UPLOAD_BODY);
    renderPage();
    await screen.findByTestId('incident-attachments-empty');

    // Relectura post-invalidación: el detalle canónico trae el adjunto nuevo.
    getMock.mockResolvedValueOnce(detailFixture({ attachments: [PDF_ITEM] }));
    const file = newPdfFile();
    selectFile(file);

    await waitFor(() => {
      expect(uploadMock).toHaveBeenCalledTimes(1);
    });
    expect(uploadMock.mock.calls[0]?.[0]).toBe(INC);
    // El File llega íntegro a la capa API (ella construye el FormData de UN part).
    expect(uploadMock.mock.calls[0]?.[1]).toBe(file);
    await waitFor(() => {
      expect(getMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
    expect(await screen.findByTestId('incident-attachment-att-pdf')).toHaveTextContent(
      'informe-junio.pdf',
    );
    // La LISTA no se invalida (los adjuntos no viajan en ella — decisión T5).
    expect(screen.queryByTestId('incident-attachment-upload-error')).not.toBeInTheDocument();
  });

  it('mientras viaja: botón deshabilitado con «Subiendo fichero…» (indicador de progreso)', async () => {
    let finishUpload!: (value: typeof UPLOAD_BODY) => void;
    uploadMock.mockReturnValue(
      new Promise((resolve) => {
        finishUpload = resolve;
      }),
    );
    renderPage();
    await screen.findByTestId('incident-attachments');
    selectFile(newPdfFile());

    const button = await screen.findByRole('button', { name: 'Subiendo fichero…' });
    expect(button).toBeDisabled();
    expect(screen.getByTestId('incident-attachments')).toHaveAttribute('aria-busy', 'true');
    finishUpload(UPLOAD_BODY);
    await waitFor(() => {
      expect(screen.getByTestId('incident-attach-button')).toBeEnabled();
    });
  });

  it('errores de subida mapeados a su clave t() (413/415/422/403/409/red)', async () => {
    const cases: Array<{ code: string; status: number; text: string }> = [
      { code: 'AttachmentTooLarge', status: 413, text: 'El fichero supera el tamaño máximo permitido (10 MB).' },
      { code: 'AttachmentInvalidType', status: 415, text: 'Tipo de fichero no admitido (el contenido no coincide con los tipos permitidos).' },
      { code: 'AttachmentInvalidSize', status: 422, text: 'El fichero está vacío.' },
      { code: 'QuotaExceeded', status: 403, text: 'Tu organización ha superado la cuota de almacenamiento de adjuntos. Contacta con el administrador.' },
      { code: 'UploadForbidden', status: 403, text: 'No tienes permiso para adjuntar ficheros a esta incidencia.' },
      { code: 'InvalidTransition', status: 409, text: 'La incidencia está cerrada: ya no se pueden adjuntar ficheros.' },
      { code: 'NetworkError', status: 0, text: 'No se pudo subir el fichero. Inténtalo de nuevo.' },
    ];
    renderPage();
    await screen.findByTestId('incident-attachments-empty');

    for (const { code, status, text } of cases) {
      uploadMock.mockRejectedValueOnce(new AuthApiError({ code, status }));
      selectFile(newPdfFile());
      const alert = await screen.findByTestId('incident-attachment-upload-error');
      await waitFor(() => {
        expect(alert).toHaveTextContent(text);
      });
      // aria-live/role de error de subida (WCAG 4.1.3).
      expect(alert).toHaveAttribute('role', 'alert');
      expect(alert).toHaveAttribute('aria-live', 'assertive');
    }
    // Un intento exitoso limpia el error anterior.
    uploadMock.mockResolvedValueOnce(UPLOAD_BODY);
    selectFile(newPdfFile());
    await waitFor(() => {
      expect(screen.queryByTestId('incident-attachment-upload-error')).not.toBeInTheDocument();
    });
  });
});

describe('preview y descarga (US-2, D5: blob autenticado por attachmentId)', () => {
  it('preview SOLO de imágenes: fetch por attachmentId → <img alt> con revoke al desmontar', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PNG_ITEM, PDF_ITEM] }));
    downloadMock.mockImplementation(() =>
      Promise.resolve(new Blob(['fake-png-bytes'], { type: 'image/png' })),
    );
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:preview-fake');
    const revokeSpy = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);

    const { unmount } = renderPage();
    const img = await screen.findByAltText('Vista previa de captura.png');
    expect(img).toHaveAttribute('src', 'blob:preview-fake');
    expect(createSpy).toHaveBeenCalled();
    // Solo la imagen viaja a fetch de preview; el PDF NO (fail-closed D5).
    await waitFor(() => {
      expect(downloadMock).toHaveBeenCalledWith(INC, 'att-png');
    });
    expect(downloadMock).not.toHaveBeenCalledWith(INC, 'att-pdf');

    unmount();
    expect(revokeSpy).toHaveBeenCalledWith('blob:preview-fake');
  });

  it('content-type no-imagen mintiendo «.png» NO se previsualiza (allowlist D5 exacta)', async () => {
    getMock.mockResolvedValue(
      detailFixture({
        attachments: [{ ...PNG_ITEM, id: 'att-svg', 'content-type': 'image/svg+xml' }],
      }),
    );
    const { container } = renderPage();
    await screen.findByTestId('incident-attachment-att-svg');
    expect(container.querySelector('img')).toBeNull();
    expect(downloadMock).not.toHaveBeenCalledWith(INC, 'att-svg');
  });

  it('preview caído (404 uniforme sin oráculo): mensaje plano, sin crudo técnico', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PNG_ITEM] }));
    downloadMock.mockRejectedValue(new AuthApiError({ code: 'IncidentNotFound', status: 404 }));
    renderPage();
    expect(await screen.findByTestId('incident-attachment-att-png-preview-failed')).toHaveTextContent(
      'No se pudo mostrar la vista previa.',
    );
  });

  it('mientras el blob del preview viaja se muestra «Cargando vista previa…»', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PNG_ITEM] }));
    let finish!: (blob: Blob) => void;
    downloadMock.mockReturnValue(
      new Promise((resolve) => {
        finish = resolve;
      }),
    );
    renderPage();
    expect(await screen.findByTestId('incident-attachment-att-png-preview-loading')).toHaveTextContent(
      'Cargando vista previa…',
    );
    finish(new Blob(['x'], { type: 'image/png' }));
    expect(await screen.findByTestId('incident-attachment-att-png-preview')).toBeInTheDocument();
  });

  it('descarga no-imagen: blob → <a download> con el nombre del contrato (nunca URL pública)', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PDF_ITEM] }));
    downloadMock.mockResolvedValue(new Blob(['%PDF-1.4'], { type: 'application/pdf' }));
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:download-fake');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);

    renderPage();
    const row = await screen.findByTestId('incident-attachment-att-pdf');
    fireEvent.click(within(row).getByRole('button', { name: 'Descargar informe-junio.pdf' }));

    await waitFor(() => {
      expect(downloadMock).toHaveBeenCalledWith(INC, 'att-pdf');
    });
    expect(clickSpy).toHaveBeenCalledTimes(1);
    const anchor = clickSpy.mock.instances[0] as HTMLAnchorElement;
    expect(anchor.download).toBe('informe-junio.pdf');
    expect(anchor.href).toBe('blob:download-fake');
    expect(screen.queryByText('No se pudo descargar el fichero.')).not.toBeInTheDocument();
    expect(createSpy).toHaveBeenCalled();
  });

  it('descarga fallida (404): aviso role=status traducido junto al botón', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PDF_ITEM] }));
    downloadMock.mockRejectedValue(new AuthApiError({ code: 'IncidentNotFound', status: 404 }));
    renderPage();
    const row = await screen.findByTestId('incident-attachment-att-pdf');
    fireEvent.click(within(row).getByRole('button', { name: 'Descargar informe-junio.pdf' }));
    expect(await within(row).findByRole('status')).toHaveTextContent(
      'No se pudo descargar el fichero.',
    );
  });

  it('«Adjuntar» abre el picker y la descarga que luego tiene éxito limpia su aviso', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PDF_ITEM] }));
    const inputClickSpy = vi
      .spyOn(HTMLInputElement.prototype, 'click')
      .mockImplementation(() => undefined);
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:retry-fake');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const anchorClickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);

    renderPage();
    const row = await screen.findByTestId('incident-attachment-att-pdf');

    // El botón visible delega en el input file oculto (affordance de teclado).
    fireEvent.click(screen.getByTestId('incident-attach-button'));
    expect(inputClickSpy).toHaveBeenCalledTimes(1);

    // Primer intento: 404 → aviso. Segundo intento: blob → <a download> y el
    // aviso desaparece (limpieza de estado, no solo del DOM).
    downloadMock.mockRejectedValueOnce(new AuthApiError({ code: 'IncidentNotFound', status: 404 }));
    fireEvent.click(within(row).getByRole('button', { name: 'Descargar informe-junio.pdf' }));
    expect(await within(row).findByRole('status')).toHaveTextContent(
      'No se pudo descargar el fichero.',
    );

    downloadMock.mockResolvedValueOnce(new Blob(['%PDF-1.4'], { type: 'application/pdf' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Descargar informe-junio.pdf' }));
    await waitFor(() => {
      expect(within(row).queryByRole('status')).toBeNull();
    });
    expect(anchorClickSpy).toHaveBeenCalledTimes(1);
    expect(createSpy).toHaveBeenCalled();
  });
});

describe('i18n ES/EN de la sección', () => {
  it('EN traduce encabezado, botón, hint y descarga', async () => {
    getMock.mockResolvedValue(detailFixture({ attachments: [PDF_ITEM] }));
    renderPage();
    await screen.findByTestId('incident-attachment-att-pdf');
    await i18n.changeLanguage('en');
    expect(screen.getByRole('heading', { name: 'Attachments' })).toBeInTheDocument();
    expect(screen.getByTestId('incident-attach-button')).toHaveTextContent('Attach');
    expect(screen.getByText('Each file can be at most 10 MB.')).toBeInTheDocument();
    expect(
      within(screen.getByTestId('incident-attachment-att-pdf')).getByRole('button', {
        name: 'Download informe-junio.pdf',
      }),
    ).toBeInTheDocument();
    await i18n.changeLanguage('es');
    expect(screen.getByRole('heading', { name: 'Adjuntos' })).toBeInTheDocument();
  });
});
