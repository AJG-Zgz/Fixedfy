/**
 * Spec 006 T6 — normalización de errores (`ticketing-errors.ts`, WIP
 * conservado): códigos estables del backend de 006, fallbacks por status sin
 * cuerpo, mapeo al selector/campo correspondiente y — requisito de privacidad
 * — el mensaje del error NUNCA contiene texto del servidor (PII).
 */
import type { components } from '@/api-client/schema';
import {
  incidentFieldForErrorCode,
  incidentFieldForServerKey,
  isQuotaExceededError,
  rejectedFieldsFromError,
  ticketingErrorFromResponse,
  ticketingErrorKey,
  TICKETING_ERROR_CODES,
  TicketingApiError,
  toTicketingError,
} from '@/features/ticketing/ticketing-errors';

type ProblemDetails = components['schemas']['ProblemDetails'];

function responseOf(status: number): Response {
  return { status } as Response;
}

describe('ticketing-errors: ticketingErrorKey (claves i18n por código)', () => {
  it.each(TICKETING_ERROR_CODES)('cada código estable %p tiene su clave', (code) => {
    expect(ticketingErrorKey(code)).toBe(`incident.errors.${code}`);
  });

  it.each(['SomethingElse', '', 'Validation'])(
    'código desconocido %p → clave de fallback Unknown',
    (code) => {
      expect(ticketingErrorKey(code)).toBe('incident.errors.Unknown');
    },
  );
});

describe('ticketing-errors: ticketingErrorFromResponse', () => {
  it('PriorizaCodigoDelCuerpo_sobreStatus', () => {
    const error = ticketingErrorFromResponse(
      { code: 'QuotaExceeded' } as ProblemDetails,
      responseOf(403),
    );
    expect(error.code).toBe('QuotaExceeded');
    expect(error.status).toBe(403);
    expect(isQuotaExceededError(error)).toBe(true);
  });

  it.each([
    [400, 'ValidationFailed'],
    [401, 'SessionExpired'],
    [403, 'Forbidden'],
    [404, 'IncidentNotFound'],
    // Spec 008 D3: adjuntos sin cuerpo utilizable (proxy) degradan a los
    // códigos estables de la allowlist.
    [413, 'Attachment.TooLarge'],
    [415, 'Attachment.InvalidType'],
    [500, 'Unknown'],
  ] as const)('sin código utilizable en %p → fallback %p (proxy sin JSON)', (status, expected) => {
    const error = ticketingErrorFromResponse(undefined, responseOf(status));
    expect(error.code).toBe(expected);
    expect(error.status).toBe(status);
  });

  it('409 sin cuerpo → InvalidTransition (subida en Closed comparte conflicto, D2 de 008)', () => {
    expect(ticketingErrorFromResponse(undefined, responseOf(409)).code).toBe('InvalidTransition');
  });

  it('CódigoEnBlancoDelCuerpo_caeAlFallbackDelStatus', () => {
    const error = ticketingErrorFromResponse({ code: '   ' } as ProblemDetails, responseOf(404));
    expect(error.code).toBe('IncidentNotFound');
  });

  it('SinPII: ni detail ni títulos del servidor viajan en el mensaje', () => {
    const error = ticketingErrorFromResponse(
      {
        code: 'ValidationFailed',
        detail: 'reporter@fixedfy.test falló el campo title',
        title: 'La incidencia de María no se creó',
        errors: { Title: ['campo obligatorio'], 'category-id': ['no activa'] },
      } as ProblemDetails,
      responseOf(400),
    );
    expect(error.message).not.toContain('reporter@fixedfy.test');
    expect(error.message).not.toContain('María');
    expect(error.message).not.toContain('campo obligatorio');
    expect(error.message).toContain('400');
    expect(error.fieldErrors['Title']).toEqual(['campo obligatorio']);
  });
});

describe('ticketing-errors: toTicketingError', () => {
  it('PasaTicketingApiError_identico', () => {
    const original = new TicketingApiError({ code: 'InvalidPriority', status: 422 });
    expect(toTicketingError(original)).toBe(original);
  });

  it('CualquierOtroFallo → NetworkError sin filtrar detalles', () => {
    const error = toTicketingError(new TypeError('Failed to fetch a https://api.test'));
    expect(error.code).toBe('NetworkError');
    expect(error.status).toBe(0);
    expect(error.message).not.toContain('api.test');
  });
});

describe('ticketing-errors: 422 → selector (D6, uniforme sin oráculo)', () => {
  it.each([
    ['InvalidCategory', 'category'],
    ['InvalidPriority', 'priority'],
    ['IncidentNotFound', null],
    ['QuotaExceeded', null],
  ] as const)('%p → selector %p', (code, expected) => {
    expect(incidentFieldForErrorCode(code)).toBe(expected);
  });
});

describe('ticketing-errors: claves de campo del 400 → campo local', () => {
  it.each([
    ['title', 'title'],
    ['Title', 'title'],
    ['IncidentTitle', 'title'],
    ['description', 'description'],
    ['category-id', 'category'],
    ['CategoryId', 'category'],
    ['priority_id', 'priority'],
    ['email', null],
  ] as const)('incidentFieldForServerKey(%p) → %p', (key, expected) => {
    expect(incidentFieldForServerKey(key)).toBe(expected);
  });

  it('rejectedFieldsFromError: deduplica alias y descarta claves ajenas', () => {
    const error = new TicketingApiError({
      code: 'ValidationFailed',
      status: 400,
      fieldErrors: { Title: ['x'], 'category-id': ['y'], CategoryId: ['z'], foo: ['w'] },
    });
    expect(rejectedFieldsFromError(error).sort()).toEqual(['category', 'title']);
  });
});
