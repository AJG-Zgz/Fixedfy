/**
 * Spec 006 T6 — paridad y cobertura del bloque i18n `incident.*` (patrón de los
 * bloques auth/twoFactorChallenge de 004/002): mismo set de claves ES/EN, todas
 * no vacías, TODOS los códigos estables de `TICKETING_ERROR_CODES` traducidos
 * (la UI no puede caer a clave huérfana) y los literales del contrato (status
 * `Open`, desviación ratificada T4) con etiqueta propia.
 */
import { i18n } from '@/i18n';
import { TICKETING_ERROR_CODES } from '@/features/ticketing/ticketing-errors';

import en from '../src/i18n/locales/en.json';
import es from '../src/i18n/locales/es.json';

const INCIDENT_KEYS = [
  'incident.tab',
  'incident.list.title',
  'incident.list.subtitle',
  'incident.list.new',
  'incident.list.empty',
  'incident.list.paginationSummary',
  'incident.list.paginationSummaryNoTotal',
  'incident.list.previousPage',
  'incident.list.nextPage',
  'incident.list.columns.reference',
  'incident.list.columns.title',
  'incident.list.columns.status',
  'incident.list.columns.category',
  'incident.list.columns.priority',
  'incident.list.columns.reporter',
  'incident.list.columns.created',
  'incident.status.Open',
  'incident.status.InProgress',
  'incident.status.Resolved',
  'incident.status.Closed',
  'incident.status.unknown',
  'incident.transition.heading',
  'incident.transition.start',
  'incident.transition.resolve',
  'incident.transition.close',
  'incident.transition.reopen',
  'incident.transition.confirm',
  'incident.transition.confirmYes',
  'incident.transition.confirmNo',
  'incident.assign.assignedTo',
  'incident.assign.unassigned',
  'incident.assign.auto',
  'incident.attachment.heading',
  'incident.attachment.none',
  'incident.attachment.add',
  'incident.attachment.uploading',
  'incident.attachment.name',
  'incident.attachment.size',
  'incident.attachment.type',
  'incident.attachment.by',
  'incident.attachment.download',
  'incident.attachment.downloaded',
  'incident.attachment.preview',
  'incident.attachment.closePreview',
  'incident.attachment.unknownName',
  'incident.comment.heading',
  'incident.comment.none',
  'incident.comment.new',
  'incident.comment.placeholder',
  'incident.comment.internalBadge',
  'incident.comment.internalLabel',
  'incident.comment.submit',
  'incident.comment.empty',
  'incident.comment.tooLong',
  'incident.timeline.heading',
  'incident.timeline.empty',
  'incident.timeline.action.IncidentCreated',
  'incident.timeline.action.IncidentStateChanged',
  'incident.timeline.action.IncidentAssigned',
  'incident.timeline.action.IncidentCommented',
  'incident.timeline.action.unknown',
  'incident.detail.heading',
  'incident.detail.reporter',
  'incident.detail.description',
  'incident.detail.updated',
  'incident.detail.notUpdated',
  'incident.detail.back',
  'incident.form.heading',
  'incident.form.subtitle',
  'incident.form.fieldTitle',
  'incident.form.fieldDescription',
  'incident.form.fieldDescriptionHint',
  'incident.form.fieldCategory',
  'incident.form.fieldPriority',
  'incident.form.noCategories',
  'incident.form.noPriorities',
  'incident.form.submit',
  'incident.form.submitting',
  'incident.form.cancel',
  'incident.created',
  'incident.createdDismiss',
  'incident.unknownReference',
  'incident.unknownTitle',
  'incident.unknownCategory',
  'incident.unknownPriority',
  'incident.unknownReporter',
  'incident.unknownDate',
  'incident.validation.titleRequired',
  'incident.validation.titleTooLong',
  'incident.validation.descriptionRequired',
  'incident.validation.descriptionTooLong',
  'incident.validation.categoryRequired',
  'incident.validation.priorityRequired',
  'incident.errors.InvalidCategory',
  'incident.errors.InvalidPriority',
  'incident.errors.IncidentNotFound',
  'incident.errors.QuotaExceeded',
  'incident.errors.ValidationFailed',
  'incident.errors.TransitionForbidden',
  'incident.errors.InvalidTransition',
  'incident.errors.InvalidTargetStatus',
  'incident.errors.AlreadyAssigned',
  'incident.errors.InvalidAssignee',
  'incident.errors.EmptyAgentPool',
  'incident.errors.InternalCommentForbidden',
  'incident.errors.UploadForbidden',
  'incident.errors.Attachment.TooLarge',
  'incident.errors.Attachment.InvalidType',
  'incident.errors.Attachment.InvalidSize',
  'incident.errors.SessionExpired',
  'incident.errors.Forbidden',
  'incident.errors.NetworkError',
  'incident.errors.Unknown',
] as const;

const flatten = (obj: Record<string, unknown>, prefix = ''): string[] =>
  Object.entries(obj).flatMap(([key, value]) =>
    typeof value === 'object' && value !== null
      ? flatten(value as Record<string, unknown>, `${prefix}${key}.`)
      : [`${prefix}${key}`],
  );

const incidentBlock = (source: Record<string, unknown>): Record<string, unknown> =>
  (source['incident'] as Record<string, unknown> | undefined) ?? {};

describe('i18n bloque incident.* (spec 006 §8, móvil)', () => {
  it.each(INCIDENT_KEYS)('la key %p existe y no está vacía en ES y EN', (key) => {
    expect(i18n.getFixedT('es')(key)).toBeTruthy();
    expect(i18n.getFixedT('en')(key)).toBeTruthy();
  });

  it('paridad exacta con el bloque ES (patrón i18n-parity) y cobertura del inventario', () => {
    const esKeys = flatten(incidentBlock(es as Record<string, unknown>));
    const enKeys = flatten(incidentBlock(en as Record<string, unknown>));
    expect(esKeys.sort()).toEqual(enKeys.sort());
    expect(esKeys.length).toBe(INCIDENT_KEYS.length);
  });

  it('bloque incident.attachment.* (008): 13 hojas exactas ES↔EN y valores ancla', () => {
    const attachmentBlock = (source: Record<string, unknown>): Record<string, unknown> =>
      ((incidentBlock(source)['attachment'] as Record<string, unknown> | undefined) ?? {});
    const esAttachment = flatten(attachmentBlock(es as Record<string, unknown>));
    expect(esAttachment.sort()).toEqual(
      flatten(attachmentBlock(en as Record<string, unknown>)).sort(),
    );
    expect(esAttachment).toHaveLength(13);
    expect(i18n.getFixedT('es')('incident.attachment.heading')).toBe('Adjuntos');
    expect(i18n.getFixedT('en')('incident.attachment.heading')).toBe('Attachments');
    // El aviso de guardado interpola el nombre cacheado (param de t(), nunca HTML).
    expect(
      i18n.getFixedT('es')('incident.attachment.downloaded', { name: 'att-1--x.pdf' }),
    ).toBe('Guardado en la caché de la app: att-1--x.pdf.');
  });

  it('códicos con punto Attachment.* → claves ANIDADAS bajo incident.errors (keySeparator)', () => {
    expect(i18n.getFixedT('es')('incident.errors.Attachment.TooLarge')).toBe(
      'El fichero supera el límite de 10 MB.',
    );
    expect(i18n.getFixedT('es')('incident.errors.Attachment.InvalidType')).toBe(
      'Ese tipo de fichero no está permitido.',
    );
    expect(i18n.getFixedT('es')('incident.errors.Attachment.InvalidSize')).toBe(
      'El fichero está vacío.',
    );
    expect(i18n.getFixedT('en')('incident.errors.UploadForbidden')).toBe(
      'You do not have permission to attach files to this incident.',
    );
  });

  it('cada código estable TICKETING_ERROR_CODES tiene su incident.errors.<code>', () => {
    for (const code of TICKETING_ERROR_CODES) {
      expect(i18n.getFixedT('es')(`incident.errors.${code}`)).toBeTruthy();
      expect(i18n.getFixedT('en')(`incident.errors.${code}`)).toBeTruthy();
    }
    // Y al revés: el inventario de claves de error ES no tiene códigos huérfanos.
    const esErrorKeys = flatten(incidentBlock(es as Record<string, unknown>))
      .filter((key) => key.startsWith('errors.'))
      .map((key) => key.slice('errors.'.length))
      .sort();
    expect(esErrorKeys).toEqual([...TICKETING_ERROR_CODES].sort());
  });

  it('status Open (literal del VO, desviación T4) etiquetado; desconocido con fallback', () => {
    expect(i18n.getFixedT('es')('incident.status.Open')).toBe('Abierta');
    expect(i18n.getFixedT('en')('incident.status.Open')).toBe('Open');
    expect(i18n.getFixedT('es')('incident.status.unknown')).toBe('Estado desconocido');
  });

  it('interpolación de paginación (X-Total-Count)', () => {
    expect(
      i18n.getFixedT('es')('incident.list.paginationSummary', {
        page: 2,
        pageCount: 3,
        total: 41,
      }),
    ).toBe('Página 2 de 3 · 41 incidencia(s) en total');
    expect(
      i18n.getFixedT('en')('incident.list.paginationSummaryNoTotal', { page: 2 }),
    ).toBe('Page 2');
  });
});
