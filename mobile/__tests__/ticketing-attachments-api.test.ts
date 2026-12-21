/**
 * Spec 008 §7 (T6 móvil) — cable REAL de adjuntos sobre el api-client generado
 * (patrón `ticketing-api.test.ts` de 006: fetch inyectado, sin red). Verifica la
 * decisión empírica de la sesión anterior: openapi-fetch@0.17 pasa la instancia
 * `FormData` TAL CUAL (sin `Content-Type: application/json`), el runtime pone
 * `multipart/form-data; boundary=…` y el part viaja como `file` con su
 * `filename` (D8: UN solo part). Cubre además: id por cuerpo 201 con fallback a
 * `Location`, errores normalizados 409/413/415/422/403/404 (con y sin código
 * utilizable en el cuerpo → fallbacks nuevos) y la descarga autenticada
 * `arrayBuffer` (Enmienda 1: SOLO por attachmentId, jamás por storageKey/URL
 * pública). La variante `sourceUri` (stream RCTNetworking desde disco) se valida
 * en la frontera PURA (`attachmentFilePart`): la proyección nativa del objeto
 * `{uri,name,type}` es `PENDING_DYNAMIC_TEST` (T7, dispositivo).
 */
import { createApiClient } from '@/api-client';
import {
  attachmentFilePart,
  buildAttachmentForm,
  createTicketingApi,
  type TicketingApi,
} from '@/features/ticketing/ticketing-api';

interface Stub {
  status: number;
  body: unknown;
  headers?: Record<string, string>;
}

type Route = { readonly stub: Stub } | { readonly raw: Response };

function jsonStub({ status, body, headers = {} }: Stub): Response {
  const payload = JSON.stringify(body);
  return {
    status,
    ok: status >= 200 && status < 300,
    headers: new Headers({ 'content-type': 'application/json', ...headers }),
    text: async () => payload,
    json: async () => body,
  } as unknown as Response;
}

interface CapturedRequest {
  url: string;
  method: string;
  contentType: string;
  rawBody: string;
}

function stubbedApi(routes: Record<string, Route>): {
  api: TicketingApi;
  requests: CapturedRequest[];
} {
  const requests: CapturedRequest[] = [];
  const client = createApiClient({
    baseUrl: 'https://api.test',
    getSession: () => null,
    fetch: async (request: Request) => {
      const withoutOrigin = request.url.replace(/^[a-z][a-z0-9+.-]*:\/\/[^/]+/iu, '');
      const path = withoutOrigin.split('?')[0] ?? '';
      const contentType = request.headers.get('content-type') ?? '';
      // El cuerpo multipart se captura CRUDO (así se prueba `name="file"` y el
      // `filename`; no se JSON-parsea porque NO es JSON).
      const rawBody = contentType.startsWith('multipart/')
        ? await request.text()
        : await request.clone().text();
      requests.push({ url: request.url, method: request.method, contentType, rawBody });
      const route = routes[path];
      if (route === undefined) {
        throw new Error(`ruta no stubbeada: ${path}`);
      }
      return 'raw' in route ? route.raw : jsonStub(route.stub);
    },
  });
  return { api: createTicketingApi(client), requests };
}

const UPLOAD_PATH = '/api/v1/incidents/inc-1/attachments';
const DOWNLOAD_PATH = '/api/v1/incidents/inc-1/attachments/att-9';

const BYTES_INPUT = {
  fileName: 'informe.pdf',
  contentType: 'application/pdf',
  bytes: new Uint8Array([0x25, 0x50, 0x44, 0x46, 0x2d, 0x31, 0x2d]), // "%PDF-1-" (magic bytes D3)
};

describe('uploadIncidentAttachment: multipart real (008 D8, UN part file)', () => {
  it('EnviaFormDataMultipart_con_part_file_y_filename (bytes → Blob con nombre)', async () => {
    const { api, requests } = stubbedApi({
      [UPLOAD_PATH]: {
        stub: {
          status: 201,
          body: { id: 'att-9', 'file-name': 'informe.pdf' },
          headers: { Location: '/api/v1/incidents/inc-1/attachments/att-9' },
        },
      },
    });
    const result = await api.uploadIncidentAttachment('inc-1', BYTES_INPUT);

    expect(requests[0]?.method).toBe('POST');
    expect(requests[0]?.url).toContain(UPLOAD_PATH);
    expect(requests[0]?.contentType.startsWith('multipart/form-data')).toBe(true);
    expect(requests[0]?.contentType).toContain('boundary=');
    expect(requests[0]?.rawBody).toContain('name="file"');
    expect(requests[0]?.rawBody).toContain('filename="informe.pdf"');
    expect(requests[0]?.rawBody).toContain('%PDF-1-');
    expect(result.attachmentId).toBe('att-9');
    expect(result.attachment['file-name']).toBe('informe.pdf');
  });

  it('CuerpoSinId → attachmentId desde Location (fallback del contrato)', async () => {
    const { api } = stubbedApi({
      [UPLOAD_PATH]: {
        stub: {
          status: 201,
          body: { 'file-name': 'foto.png' },
          headers: { Location: 'https://api.test/api/v1/incidents/inc-1/attachments/att-42' },
        },
      },
    });
    const result = await api.uploadIncidentAttachment('inc-1', BYTES_INPUT);
    expect(result.attachmentId).toBe('att-42');
  });

  it('CuerpoConId_gana_sobre_Location (fuente primaria = 201)', async () => {
    const { api } = stubbedApi({
      [UPLOAD_PATH]: {
        stub: {
          status: 201,
          body: { id: 'att-body' },
          headers: { Location: '/api/v1/incidents/inc-1/attachments/att-location' },
        },
      },
    });
    const result = await api.uploadIncidentAttachment('inc-1', BYTES_INPUT);
    expect(result.attachmentId).toBe('att-body');
  });

  it.each([
    [403, 'UploadForbidden'],
    [403, 'QuotaExceeded'],
    [409, 'InvalidTransition'],
    [413, 'Attachment.TooLarge'],
    [415, 'Attachment.InvalidType'],
    [422, 'Attachment.InvalidSize'],
    [404, 'IncidentNotFound'],
  ] as const)(
    'error %p %p se propaga como TicketingApiError con código estable',
    async (status, code) => {
      const { api } = stubbedApi({ [UPLOAD_PATH]: { stub: { status, body: { code } } } });
      await expect(api.uploadIncidentAttachment('inc-1', BYTES_INPUT)).rejects.toMatchObject({
        code,
        status,
      });
    },
  );

  it('413 sin cuerpo utilizable → fallback Attachment.TooLarge (proxy sin JSON)', async () => {
    const { api } = stubbedApi({ [UPLOAD_PATH]: { stub: { status: 413, body: {} } } });
    await expect(api.uploadIncidentAttachment('inc-1', BYTES_INPUT)).rejects.toMatchObject({
      code: 'Attachment.TooLarge',
      status: 413,
    });
  });

  it('415 sin cuerpo utilizable → fallback Attachment.InvalidType', async () => {
    const { api } = stubbedApi({ [UPLOAD_PATH]: { stub: { status: 415, body: {} } } });
    await expect(api.uploadIncidentAttachment('inc-1', BYTES_INPUT)).rejects.toMatchObject({
      code: 'Attachment.InvalidType',
      status: 415,
    });
  });

  it('Fallo de red → NetworkError sin filtrar el mensaje original', async () => {
    const client = createApiClient({
      baseUrl: 'https://api.test',
      getSession: () => null,
      fetch: async () => {
        throw new TypeError('net::ERR https://api.test/...');
      },
    });
    const api = createTicketingApi(client);
    const error = await api
      .uploadIncidentAttachment('inc-1', BYTES_INPUT)
      .catch((cause: unknown) => cause);
    expect((error as { code?: string }).code).toBe('NetworkError');
    expect((error as Error).message).not.toContain('api.test');
  });
});

describe('attachmentFilePart / buildAttachmentForm (frontera binaria)', () => {
  it('sourceUri → objeto RN {uri,name,type} (stream desde disco; sin buffer 10 MB en JS)', () => {
    const part = attachmentFilePart({
      fileName: 'foto.png',
      contentType: 'image/png',
      sourceUri: 'file:///documents/foto.png',
    });
    expect(part).toEqual({
      uri: 'file:///documents/foto.png',
      name: 'foto.png',
      type: 'image/png',
    });
  });

  it('bytes → Blob con el MIME declarado (el backend revalida, D3)', () => {
    const part = attachmentFilePart(BYTES_INPUT);
    expect(part).toBeInstanceOf(Blob);
    expect((part as Blob).type).toBe('application/pdf');
  });

  it('buildAttachmentForm: UN solo entry llamado file (D8)', () => {
    const form = buildAttachmentForm(BYTES_INPUT);
    expect(form).toBeInstanceOf(FormData);
    expect([...form.keys()]).toEqual(['file']);
    const value = form.get('file');
    expect(value).toBeInstanceOf(Blob);
  });

  it('buildAttachmentForm(sourceUri): FormData montada sin romper el part (en RN el objeto se streama — T7)', () => {
    const form = buildAttachmentForm({
      fileName: 'x.txt',
      contentType: 'text/plain',
      sourceUri: 'content://provider/x.txt',
    });
    expect([...form.keys()]).toEqual(['file']);
    // En Node/jsdom la forma `{uri}` se coacciona a string; la semántica nativa
    // (RCTNetworking reconoce el objeto y streama) es PENDING_DYNAMIC_TEST.
    expect(typeof form.get('file')).toBe('string');
  });
});

describe('downloadIncidentAttachment: binario autenticado (Enmienda 1)', () => {
  const binaryResponse = (bytes: Uint8Array): Response =>
    ({
      status: 200,
      ok: true,
      headers: new Headers({
        'content-type': 'application/octet-stream',
        'content-disposition': 'attachment; filename="informe.pdf"',
      }),
      arrayBuffer: async () =>
        bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength),
      text: async () => '',
      json: async () => {
        throw new Error('no es JSON');
      },
    }) as unknown as Response;

  it('GET por attachmentId (jamás storageKey) → Uint8Array exacto', async () => {
    const bytes = new Uint8Array([1, 2, 3, 250]);
    const { api, requests } = stubbedApi({ [DOWNLOAD_PATH]: { raw: binaryResponse(bytes) } });
    const got = await api.downloadIncidentAttachment('inc-1', 'att-9');
    expect(Array.from(got)).toEqual([1, 2, 3, 250]);
    expect(requests[0]?.method).toBe('GET');
    expect(requests[0]?.url).toContain(DOWNLOAD_PATH);
    // El id viaja SOLO en la ruta: ni storageKey ni URLs firmadas por ningún lado.
    expect(requests[0]?.url.toLowerCase()).not.toContain('storage');
  });

  it('404 uniforme (adjunto ajeno/inexistente) → IncidentNotFound', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents/inc-1/attachments/no-existe': {
        stub: { status: 404, body: { code: 'IncidentNotFound' } },
      },
    });
    await expect(api.downloadIncidentAttachment('inc-1', 'no-existe')).rejects.toMatchObject({
      code: 'IncidentNotFound',
      status: 404,
    });
  });

  it('Fallo de red en la descarga → NetworkError (nunca texto crudo)', async () => {
    const client = createApiClient({
      baseUrl: 'https://api.test',
      getSession: () => null,
      fetch: async () => {
        throw new TypeError('offline https://api.test/...');
      },
    });
    const api = createTicketingApi(client);
    const error = await api
      .downloadIncidentAttachment('inc-1', 'att-9')
      .catch((cause: unknown) => cause);
    expect((error as { code?: string }).code).toBe('NetworkError');
  });
});
