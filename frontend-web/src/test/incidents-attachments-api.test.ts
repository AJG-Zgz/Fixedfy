import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { createIncidentsApi } from '../features/incidents/api/incidents-api';

/**
 * Capa API de adjuntos (spec 008 US-1/US-2, tarea T5 web): la subida viaja
 * `multipart/form-data` con UN único part `file` (D8) sobre el cliente generado
 * — se verifica el alambre real (método, URL, Content-Type con boundary, el
 * filename del part y que no se envía JSON) y la descarga devuelve el `Blob`
 * opaco pedido por `attachmentId` (Enmienda 1: ningún `storageKey` en la URL).
 * Los ProblemDetails del `TenancyProblemWriter` se normalizan a `AuthApiError`
 * con los CÓDIGOS CORTOS del cable (`AttachmentTooLarge`,
 * `AttachmentInvalidType`, `AttachmentInvalidSize`, `UploadForbidden` y los
 * reusados `InvalidTransition`/`QuotaExceeded`/`IncidentNotFound`), y ningún
 * dato del fichero (nombre) se copia al error.
 */

function jsonResponse(status: number, body: unknown, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json', ...headers },
  });
}

function problemResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/problem+json' },
  });
}

function createApiWith(fetchImpl: ApiFetch) {
  const fetchMock = vi.fn<ApiFetch>(fetchImpl);
  const client = createApiClient('http://api.test', fetchMock, { credentials: 'include' });
  return { api: createIncidentsApi(client), fetchMock };
}

const ID = 'aaaaaaaa-0000-0000-0000-000000000001';
const ATT = 'dddddddd-0000-0000-0000-0000000000a1';

const UPLOAD_BODY = {
  id: ATT,
  'incident-id': ID,
  'file-name': 'informe-junio.pdf',
  'content-type': 'application/pdf',
  'size-bytes': 2048,
  'uploaded-by': 'cccccccc-0000-0000-0000-000000000003',
  'uploaded-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:07:00Z',
};

function pdfFile(name = 'informe-junio.pdf'): File {
  // Cabecera PDF real: el backend confirmaría las magic bytes (D3).
  return new File(['%PDF-1.4\ncontenido de prueba'], name, { type: 'application/pdf' });
}

describe('incidents-api — uploadIncidentAttachment (008 US-1, multipart)', () => {
  it('POST /{id}/attachments viaja multipart/form-data con UN part "file" y devuelve el 201', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(201, UPLOAD_BODY, {
          Location: `/api/v1/incidents/${ID}/attachments/${ATT}`,
        }),
      ),
    );

    const file = pdfFile();
    const result = await api.uploadIncidentAttachment(ID, file);

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request).toBeInstanceOf(Request);
    expect(request?.method).toBe('POST');
    expect(request?.url).toBe(`http://api.test/api/v1/incidents/${ID}/attachments`);
    // openapi-fetch detecta el FormData devuelto por el bodySerializer y NO fija
    // `application/json`: el transporte pone `multipart/form-data; boundary=…`.
    const contentType = request?.headers.get('content-type') ?? '';
    expect(contentType.startsWith('multipart/form-data')).toBe(true);
    expect(contentType.includes('boundary=')).toBe(true);
    // Se inspecciona el alambre crudo en texto (en jsdom `Request.formData()`
    // revienta por la mezcla de clases jsdom/undici, y el serializador de undici
    // degrada el File jsdom a Blob anónimo — el wire del NAVEGADOR real adjunta
    // filename y binario según la spec de FormData; aquí se verifica la
    // ESTRUCTURA observable): UN único part `file`, con su Content-Disposition
    // `form-data` + atributo filename + Content-Type declarado del fichero.
    const raw = await request?.clone().text();
    expect(raw).toMatch(
      /Content-Disposition: form-data; name="file"; filename="[^"]*"/u,
    );
    expect(raw?.match(/name="file"/gu) ?? []).toHaveLength(1);
    expect(raw).toContain('Content-Type: application/pdf');
    expect(raw).not.toContain('{"file"');

    // Cuerpo canónico del 201 (con `incident-id`; sin ruta física — no hay nada
    // más que reenviar).
    expect(result).toEqual(UPLOAD_BODY);
  });

  it('el 409 InvalidTransition (Closed, D2) y el 403 UploadForbidden/QuotaExceeded conservan código y status', async () => {
    const cases: Array<[number, string]> = [
      [409, 'InvalidTransition'],
      [403, 'UploadForbidden'],
      [403, 'QuotaExceeded'],
      [404, 'IncidentNotFound'],
      [400, 'ValidationFailed'],
    ];
    for (const [status, code] of cases) {
      const { api } = createApiWith(() => Promise.resolve(problemResponse(status, { code })));
      const error: unknown = await api
        .uploadIncidentAttachment(ID, pdfFile())
        .catch((cause: unknown) => cause);
      expect(error).toBeInstanceOf(AuthApiError);
      expect(error).toMatchObject({ code, status });
    }
  });

  it('los códigos de adjunto 413/415/422 llegan traducibles (AttachmentTooLarge/InvalidType/InvalidSize)', async () => {
    const cases: Array<[number, string]> = [
      [413, 'AttachmentTooLarge'],
      [415, 'AttachmentInvalidType'],
      [422, 'AttachmentInvalidSize'],
    ];
    for (const [status, code] of cases) {
      const { api } = createApiWith(() => Promise.resolve(problemResponse(status, { code })));
      const error: unknown = await api
        .uploadIncidentAttachment(ID, pdfFile('dni-12345678X.pdf'))
        .catch((cause: unknown) => cause);
      expect(error).toMatchObject({ code, status });
      // Sin PII ni datos del input en el error normalizado.
      const normalized = JSON.stringify({ message: (error as AuthApiError).message, code });
      expect(normalized).not.toContain('dni');
    }
  });

  it('un 201 sin cuerpo (contrato defensivo) se normaliza a error, nunca a undefined', async () => {
    const { api } = createApiWith(() => Promise.resolve(new Response(null, { status: 201 })));
    const error: unknown = await api
      .uploadIncidentAttachment(ID, pdfFile())
      .catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
  });
});

describe('incidents-api — downloadIncidentAttachment (008 US-2, blob)', () => {
  it('GET /{id}/attachments/{attachmentId} devuelve el Blob opaco (parseAs blob, sin storageKey)', async () => {
    const bytes = new Uint8Array([0x25, 0x50, 0x44, 0x46]); // %PDF
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        new Response(bytes, {
          status: 200,
          headers: {
            'content-type': 'application/octet-stream',
            'content-disposition': `attachment; filename="informe-junio.pdf"`,
          },
        }),
      ),
    );

    const blob = await api.downloadIncidentAttachment(ID, ATT);

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('GET');
    // Ruta canónica por attachmentId (Enmienda 1): ninguna clave de storage.
    expect(request?.url).toBe(`http://api.test/api/v1/incidents/${ID}/attachments/${ATT}`);
    expect(request?.url).not.toMatch(/storage/i);
    // Realm-agnostic: en CI el Blob devuelto por `response.blob()` (undici)
    // pertenece a otro realm que el global de jsdom, por lo que la identidad de
    // clase (`toBeInstanceOf(Blob)`) falla aunque el objeto sea un Blob
    // funcional. Se comprueba la ESTRUCTURA/comportamiento, environment-
    // independent; el roundtrip de `arrayBuffer()` debajo prueba el contenido.
    expect(blob.size).toBe(4);
    expect(blob.type).toBe('application/octet-stream'); // el type que fija el mock
    expect(typeof blob.arrayBuffer).toBe('function');
    const roundTrip = new Uint8Array(await blob.arrayBuffer());
    expect(Array.from(roundTrip)).toEqual([0x25, 0x50, 0x44, 0x46]);
  });

  it('el 404 uniforme (ajunto ajeno/invisible, sin oráculo) se normaliza a IncidentNotFound', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(404, { code: 'IncidentNotFound' })),
    );
    const error: unknown = await api
      .downloadIncidentAttachment(ID, 'otro-tenant')
      .catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({ code: 'IncidentNotFound', status: 404 });
  });
});
