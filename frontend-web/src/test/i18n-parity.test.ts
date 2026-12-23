import { describe, expect, it } from 'vitest';
import { AUTH_ERROR_CODES } from '../features/auth/api/auth-errors';
import { CHANGE_PASSWORD_ERROR_CODES } from '../features/auth/api/change-password-errors';
import { TWO_FACTOR_ERROR_CODES } from '../features/auth/two-factor/api/two-factor-errors';
import {
  PRIVACY_DELETE_ERROR_CODES,
  PRIVACY_EXPORT_ERROR_CODES,
} from '../features/privacy/api/privacy-errors';
import { INCIDENT_ERROR_CODES } from '../features/incidents/api/incidents-errors';
import { TAXONOMY_ERROR_CODES } from '../features/taxonomy/api/taxonomy-errors';
import { USERS_ERROR_CODES } from '../features/users/api/users-errors';
import en from '../i18n/locales/en.json';
import es from '../i18n/locales/es.json';

/**
 * T7.3 — paridad de keys ES/EN. Espejo local del job CI 9.2 (design.md dec. 9:
 * compara SETS de keys, ausentes Y sobrantes) y del set exacto de specs/001 §7
 * ampliado con el namespace `auth` de identity-auth (tareas 5.1–5.5) y con las
 * raíces `nav`, `passwordPolicy`, `changePassword` y `users` de specs/003 (T7).
 */
const BASE_KEYS = [
  'app.title',
  'common.error.generic',
  'common.loading',
  'common.retry',
  'health.status.degraded',
  'health.status.healthy',
];

const AUTH_KEYS = [
  'auth.title',
  'auth.subtitle',
  'auth.email',
  'auth.password',
  'auth.submit',
  'auth.submitting',
  'auth.retryInSeconds',
  'auth.validation.emailInvalid',
  'auth.validation.passwordRequired',
  ...AUTH_ERROR_CODES.map((code) => `auth.errors.${code}`),
];

// spec 003 (T7): navegación del shell autenticado; spec 004 (WEB-01): entrada de
// seguridad; (WEB-02): entrada de privacidad RGPD; spec 005 (T5): taxonomía.
const NAV_KEYS = ['nav.home', 'nav.incidents', 'nav.label', 'nav.security', 'nav.privacy', 'nav.taxonomy'];

// Espejo local de la política del VO `Password` (mensajes zod compartidos por
// invitación y cambio propio).
const PASSWORD_POLICY_KEYS = [
  'passwordPolicy.hint',
  'passwordPolicy.tooShort',
  'passwordPolicy.tooLong',
  'passwordPolicy.uppercase',
  'passwordPolicy.lowercase',
  'passwordPolicy.digit',
  'passwordPolicy.symbol',
];

const CHANGE_PASSWORD_KEYS = [
  'changePassword.title',
  'changePassword.subtitle',
  'changePassword.currentPassword',
  'changePassword.newPassword',
  'changePassword.submit',
  'changePassword.submitting',
  'changePassword.retryInSeconds',
  'changePassword.validation.currentRequired',
  'changePassword.validation.newRequired',
  ...CHANGE_PASSWORD_ERROR_CODES.map((code) => `changePassword.errors.${code}`),
];

const USERS_KEYS = [
  'users.title',
  'users.subtitle',
  'users.email',
  'users.initialPassword',
  'users.invite',
  'users.inviting',
  'users.inviteTitle',
  'users.inviteSuccess',
  'users.rolePlaceholder',
  'users.activate',
  'users.deactivate',
  'users.deactivateConfirm',
  'users.confirm',
  'users.cancel',
  'users.applyRole',
  'users.empty',
  'users.unknownDate',
  'users.notApplicable',
  'users.accessDenied',
  'users.paginationSummary',
  'users.previousPage',
  'users.nextPage',
  'users.pageSize',
  'users.retryInSeconds',
  'users.manageActivated',
  'users.manageDeactivated',
  'users.manageRoleChanged',
  'users.role.label',
  'users.role.TenantAdmin',
  'users.role.Agent',
  'users.role.Reporter',
  'users.role.unknown',
  'users.status.invited',
  'users.status.active',
  'users.status.deactivated',
  'users.status.unknown',
  'users.columns.email',
  'users.columns.role',
  'users.columns.status',
  'users.columns.createdAt',
  'users.columns.activatedAt',
  'users.columns.actions',
  'users.validation.emailInvalid',
  'users.validation.roleRequired',
  'users.validation.passwordRequired',
  ...USERS_ERROR_CODES.map((code) => `users.errors.${code}`),
];

// spec 004 (WEB-01): 2FA — página de seguridad, challenge de login, códigos de
// recuperación, regenerar/desactivar, gate y errores por código ProblemDetails.
const TWO_FACTOR_KEYS = [
  'twoFactor.retryInSeconds',
  'twoFactor.modal.close',
  'twoFactor.settings.title',
  'twoFactor.settings.subtitle',
  'twoFactor.settings.stateLabel',
  'twoFactor.settings.enabled',
  'twoFactor.settings.disabled',
  'twoFactor.settings.enabledNote',
  'twoFactor.settings.disabledNote',
  'twoFactor.settings.lossWarning',
  'twoFactor.settings.enableAction',
  'twoFactor.settings.enabling',
  'twoFactor.settings.regenerateAction',
  'twoFactor.settings.disableAction',
  'twoFactor.settings.activated',
  'twoFactor.settings.regenerated',
  'twoFactor.settings.disabledDone',
  'twoFactor.settings.alreadyEnabled',
  'twoFactor.settings.setupCancelled',
  'twoFactor.gate.message',
  'twoFactor.setup.title',
  'twoFactor.setup.intro',
  'twoFactor.setup.qrAlt',
  'twoFactor.setup.qrFailed',
  'twoFactor.setup.secretLabel',
  'twoFactor.setup.copySecret',
  'twoFactor.setup.secretCopied',
  'twoFactor.setup.step2Title',
  'twoFactor.setup.codeLabel',
  'twoFactor.setup.activate',
  'twoFactor.setup.activating',
  'twoFactor.setup.cancel',
  'twoFactor.challenge.title',
  'twoFactor.challenge.subtitle',
  'twoFactor.challenge.codeLabel',
  'twoFactor.challenge.submit',
  'twoFactor.challenge.submitting',
  'twoFactor.challenge.expiresHint',
  'twoFactor.challenge.expired',
  'twoFactor.challenge.locked',
  'twoFactor.challenge.relogin',
  'twoFactor.recovery.title',
  'twoFactor.recovery.intro',
  'twoFactor.recovery.warning',
  'twoFactor.recovery.listLabel',
  'twoFactor.recovery.copy',
  'twoFactor.recovery.copied',
  'twoFactor.recovery.copyUnavailable',
  'twoFactor.recovery.savedCheckbox',
  'twoFactor.recovery.close',
  'twoFactor.regenerate.title',
  'twoFactor.regenerate.intro',
  'twoFactor.regenerate.warning',
  'twoFactor.regenerate.codeLabel',
  'twoFactor.regenerate.confirm',
  'twoFactor.regenerate.working',
  'twoFactor.regenerate.cancel',
  'twoFactor.disable.title',
  'twoFactor.disable.intro',
  'twoFactor.disable.warning',
  'twoFactor.disable.continue',
  'twoFactor.disable.cancel',
  'twoFactor.disable.passwordLabel',
  'twoFactor.disable.codeLabel',
  'twoFactor.disable.confirm',
  'twoFactor.disable.working',
  'twoFactor.validation.codeRequired',
  'twoFactor.validation.totpRequired',
  'twoFactor.validation.totpFormat',
  'twoFactor.validation.codeFormat',
  'twoFactor.validation.passwordRequired',
  ...TWO_FACTOR_ERROR_CODES.map((code) => `twoFactor.errors.${code}`),
];

// spec 004 (WEB-02/T8): privacidad RGPD — export descargable, borrado con doble
// confirmación (password + factor opcional por limitación MVP) y errores por
// código con texto propio por acción (el mismo código significa cosas distintas).
const PRIVACY_KEYS = [
  'privacy.title',
  'privacy.subtitle',
  'privacy.retryInSeconds',
  'privacy.export.title',
  'privacy.export.intro',
  'privacy.export.privacyNote',
  'privacy.export.action',
  'privacy.export.working',
  'privacy.export.started',
  ...PRIVACY_EXPORT_ERROR_CODES.map((code) => `privacy.export.errors.${code}`),
  'privacy.delete.title',
  'privacy.delete.intro',
  'privacy.delete.irreversible',
  'privacy.delete.action',
  'privacy.delete.modalTitle',
  'privacy.delete.step1Intro',
  'privacy.delete.step1Warning',
  'privacy.delete.continue',
  'privacy.delete.cancel',
  'privacy.delete.passwordLabel',
  'privacy.delete.codeLabel',
  'privacy.delete.codeHint',
  'privacy.delete.confirm',
  'privacy.delete.working',
  ...PRIVACY_DELETE_ERROR_CODES.map((code) => `privacy.delete.errors.${code}`),
  'privacy.validation.passwordRequired',
  'privacy.validation.codeFormat',
  'privacy.deleted.title',
  'privacy.deleted.message',
  'privacy.deleted.loginAction',
];

// spec 005 (T5): taxonomía — pantalla Configuración → Taxonomía (pestañas,
// crear/editar, desactivar/reactivar con confirmación) y errores por código
// ProblemDetails del contrato de T4 (paridad ES/EN verificada aquí).
const TAXONOMY_KEYS = [
  'taxonomy.title',
  'taxonomy.subtitle',
  'taxonomy.accessDenied',
  'taxonomy.tabs.label',
  'taxonomy.tabs.categories',
  'taxonomy.tabs.priorities',
  'taxonomy.columns.name',
  'taxonomy.columns.description',
  'taxonomy.columns.sortOrder',
  'taxonomy.columns.status',
  'taxonomy.columns.createdAt',
  'taxonomy.columns.actions',
  'taxonomy.status.active',
  'taxonomy.status.inactive',
  'taxonomy.noDescription',
  'taxonomy.unknownDate',
  'taxonomy.fields.name',
  'taxonomy.fields.description',
  'taxonomy.fields.descriptionHint',
  'taxonomy.fields.sortOrder',
  'taxonomy.fields.sortOrderHint',
  'taxonomy.fields.status',
  'taxonomy.createCategory.title',
  'taxonomy.createCategory.submit',
  'taxonomy.createCategory.submitting',
  'taxonomy.createCategory.success',
  'taxonomy.createPriority.title',
  'taxonomy.createPriority.submit',
  'taxonomy.createPriority.submitting',
  'taxonomy.createPriority.success',
  'taxonomy.edit.action',
  'taxonomy.edit.categoryTitle',
  'taxonomy.edit.priorityTitle',
  'taxonomy.edit.save',
  'taxonomy.edit.saving',
  'taxonomy.edit.success',
  'taxonomy.deactivate.action',
  'taxonomy.deactivate.title',
  'taxonomy.deactivate.warning',
  'taxonomy.deactivate.confirm',
  'taxonomy.deactivate.working',
  'taxonomy.deactivate.success',
  'taxonomy.reactivate.action',
  'taxonomy.reactivate.title',
  'taxonomy.reactivate.info',
  'taxonomy.reactivate.confirm',
  'taxonomy.reactivate.working',
  'taxonomy.reactivate.success',
  'taxonomy.cancel',
  'taxonomy.emptyCategories',
  'taxonomy.emptyPriorities',
  'taxonomy.validation.nameRequired',
  'taxonomy.validation.nameTooLong',
  'taxonomy.validation.descriptionTooLong',
  'taxonomy.validation.sortOrderInvalid',
  ...TAXONOMY_ERROR_CODES.map((code) => `taxonomy.errors.${code}`),
];

// spec 006 (T5): incidencias — board paginado (lista), formulario de alta con
// selectores de taxonomía solo-activos, detalle en texto plano (D2) y errores por
// código ProblemDetails del contrato de T4/T8. spec 007 (T5): ciclo de vida web —
// chip extendido (InProgress/Resolved/Closed), barra de transiciones (D5/D2 con
// confirmación solo en Cerrar), panel de asignación (auto + manual solo-Admin),
// conversación público/interno (D9) e historial (timeline D4) — paridad ES/EN
// verificada aquí; los códigos nuevos de error viajan por INCIDENT_ERROR_CODES.
const INCIDENTS_KEYS = [
  'incident.list.title',
  'incident.list.subtitle',
  'incident.list.new',
  'incident.list.empty',
  'incident.list.paginationSummary',
  'incident.list.previousPage',
  'incident.list.nextPage',
  'incident.list.pageSize',
  'incident.list.columns.reference',
  'incident.list.columns.title',
  'incident.list.columns.status',
  'incident.list.columns.category',
  'incident.list.columns.priority',
  'incident.list.columns.reporter',
  'incident.list.columns.created',
  'incident.list.columns.assignee',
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
  'incident.transition.closeConfirm',
  'incident.transition.confirm',
  'incident.transition.cancel',
  'incident.assign.heading',
  'incident.assign.unassigned',
  'incident.assign.assignedTo',
  'incident.assign.assignedAt',
  'incident.assign.unresolved',
  'incident.assign.auto',
  'incident.assign.manualLabel',
  'incident.assign.manualPlaceholder',
  'incident.assign.apply',
  'incident.assign.noCandidates',
  'incident.comment.heading',
  'incident.comment.empty',
  'incident.comment.internal',
  'incident.comment.bodyLabel',
  'incident.comment.bodyHint',
  'incident.comment.internalToggle',
  'incident.comment.internalOnHint',
  'incident.comment.internalOffHint',
  'incident.comment.submit',
  'incident.comment.submitting',
  'incident.comment.unknownAuthor',
  // Spec 008 (T5): sección de adjuntos en el detalle — subida (add/addButton/
  // uploading/hint), listado con etiquetas (heading/empty/name/type/size/
  // uploadedAt/uploadedBy + fallbacks unknown*), preview de imágenes solo para
  // tipos seguros D5 (preview/previewLoading/previewFailed), descarga por
  // attachmentId (download/downloadButton/downloadFailed) y errores de subida
  // con redacción propia (tooLarge/invalidType/invalidSize/quota/closed/
  // uploadFailed); los códigos del cable viajan además por
  // `incident.errors.*` vía INCIDENT_ERROR_CODES (AttachmentTooLarge,
  // AttachmentInvalidType, AttachmentInvalidSize, UploadForbidden).
  'incident.attachment.heading',
  'incident.attachment.empty',
  'incident.attachment.add',
  'incident.attachment.addButton',
  'incident.attachment.uploading',
  'incident.attachment.hint',
  'incident.attachment.name',
  'incident.attachment.type',
  'incident.attachment.size',
  'incident.attachment.uploadedAt',
  'incident.attachment.uploadedBy',
  'incident.attachment.unknownName',
  'incident.attachment.unknownType',
  'incident.attachment.unknownSize',
  'incident.attachment.unknownUploader',
  'incident.attachment.download',
  'incident.attachment.downloadButton',
  'incident.attachment.downloadFailed',
  'incident.attachment.preview',
  'incident.attachment.previewLoading',
  'incident.attachment.previewFailed',
  'incident.attachment.tooLarge',
  'incident.attachment.invalidType',
  'incident.attachment.invalidSize',
  'incident.attachment.quota',
  'incident.attachment.closed',
  'incident.attachment.uploadFailed',
  'incident.timeline.heading',
  'incident.timeline.empty',
  'incident.timeline.unknownActor',
  'incident.timeline.action.IncidentCreated',
  'incident.timeline.action.IncidentStateChanged',
  'incident.timeline.action.IncidentAssigned',
  'incident.timeline.action.IncidentCommented',
  'incident.timeline.action.unknown',
  'incident.detail.heading',
  'incident.detail.subtitle',
  'incident.detail.description',
  'incident.detail.updated',
  'incident.detail.notUpdated',
  'incident.detail.back',
  'incident.form.heading',
  'incident.form.title',
  'incident.form.subtitle',
  'incident.form.fieldTitle',
  'incident.form.fieldDescription',
  'incident.form.fieldDescriptionHint',
  'incident.form.fieldCategory',
  'incident.form.categoryPlaceholder',
  'incident.form.fieldPriority',
  'incident.form.priorityPlaceholder',
  'incident.form.noCategories',
  'incident.form.noPriorities',
  'incident.form.submit',
  'incident.form.submitting',
  'incident.form.back',
  'incident.created',
  'incident.createdDismiss',
  'incident.unknownReference',
  'incident.unknownCategory',
  'incident.unknownPriority',
  'incident.unknownReporter',
  'incident.unknownDate',
  'incident.unknownTitle',
  'incident.validation.titleRequired',
  'incident.validation.titleTooLong',
  'incident.validation.descriptionRequired',
  'incident.validation.descriptionTooLong',
  'incident.validation.categoryRequired',
  'incident.validation.priorityRequired',
  'incident.validation.bodyRequired',
  'incident.validation.bodyTooLong',
  ...INCIDENT_ERROR_CODES.map((code) => `incident.errors.${code}`),
];

// spec 009 (T4): campana + feed de notificaciones — badge con contador (plural
// i18next *_one/*_other), estados vacío/carga/error, acción marcar leída,
// nombres de los 6 tipos del contrato kebab + fallback `unknown`, y fechas
// relativas. Paridad ES/EN exacta verificada aquí (CI 9.2).
const NOTIFICATIONS_KEYS = [
  'notifications.title',
  'notifications.panelLabel',
  'notifications.labelUnread_one',
  'notifications.labelUnread_other',
  'notifications.loading',
  'notifications.empty',
  'notifications.loadMore',
  'notifications.markReadAria',
  'notifications.unread',
  'notifications.justNow',
  'notifications.minutesAgo_one',
  'notifications.minutesAgo_other',
  'notifications.hoursAgo_one',
  'notifications.hoursAgo_other',
  'notifications.daysAgo_one',
  'notifications.daysAgo_other',
  'notifications.unknownDate',
  'notifications.error.feed',
  'notifications.error.markRead',
  'notifications.types.incident-created',
  'notifications.types.incident-assigned',
  'notifications.types.incident-state-resolved',
  'notifications.types.incident-state-rejected',
  'notifications.types.incident-commented',
  'notifications.types.incident-attachment-added',
  'notifications.types.unknown',
];

const EXPECTED_KEYS = [
  ...BASE_KEYS,
  ...AUTH_KEYS,
  ...NAV_KEYS,
  ...PASSWORD_POLICY_KEYS,
  ...CHANGE_PASSWORD_KEYS,
  ...USERS_KEYS,
  ...TWO_FACTOR_KEYS,
  ...PRIVACY_KEYS,
  ...TAXONOMY_KEYS,
  ...INCIDENTS_KEYS,
  ...NOTIFICATIONS_KEYS,
].sort();

type JsonTree = Record<string, unknown>;

/** Aplana un objeto JSON anidado a claves punteadas (hojas = string). */
function flattenKeys(value: JsonTree, prefix = ''): string[] {
  const keys: string[] = [];
  for (const [childKey, childValue] of Object.entries(value)) {
    const dottedKey = prefix === '' ? childKey : `${prefix}.${childKey}`;
    if (typeof childValue === 'string') {
      keys.push(dottedKey);
    } else if (childValue !== null && typeof childValue === 'object') {
      keys.push(...flattenKeys(childValue as JsonTree, dottedKey));
    } else {
      keys.push(`${dottedKey}!<no-string>`);
    }
  }
  return keys;
}

function leafValues(value: JsonTree, prefix = ''): Array<[string, string]> {
  const leaves: Array<[string, string]> = [];
  for (const [childKey, childValue] of Object.entries(value)) {
    const dottedKey = prefix === '' ? childKey : `${prefix}.${childKey}`;
    if (typeof childValue === 'string') {
      leaves.push([dottedKey, childValue]);
    } else if (childValue !== null && typeof childValue === 'object') {
      leaves.push(...leafValues(childValue as JsonTree, dottedKey));
    }
  }
  return leaves;
}

describe('paridad de keys i18n (T7.3, espejo del job CI 9.2)', () => {
  const esKeys = flattenKeys(es).sort();
  const enKeys = flattenKeys(en).sort();

  it('es.json contiene exactamente las keys base + auth + tenancy (003)', () => {
    expect(esKeys).toEqual(EXPECTED_KEYS);
  });

  it('en.json contiene exactamente las keys base + auth + tenancy (003)', () => {
    expect(enKeys).toEqual(EXPECTED_KEYS);
  });

  it('todo código de error auth tiene traducción ES y EN', () => {
    for (const code of AUTH_ERROR_CODES) {
      expect(es.auth.errors).toHaveProperty(code);
      expect(en.auth.errors).toHaveProperty(code);
    }
  });

  it('todo código de error de change-password y users tiene traducción ES y EN', () => {
    for (const code of CHANGE_PASSWORD_ERROR_CODES) {
      expect(es.changePassword.errors).toHaveProperty(code);
      expect(en.changePassword.errors).toHaveProperty(code);
    }
    for (const code of USERS_ERROR_CODES) {
      expect(es.users.errors).toHaveProperty(code);
      expect(en.users.errors).toHaveProperty(code);
    }
    for (const code of TWO_FACTOR_ERROR_CODES) {
      expect(es.twoFactor.errors).toHaveProperty(code);
      expect(en.twoFactor.errors).toHaveProperty(code);
    }
    for (const code of PRIVACY_EXPORT_ERROR_CODES) {
      expect(es.privacy.export.errors).toHaveProperty(code);
      expect(en.privacy.export.errors).toHaveProperty(code);
    }
    for (const code of PRIVACY_DELETE_ERROR_CODES) {
      expect(es.privacy.delete.errors).toHaveProperty(code);
      expect(en.privacy.delete.errors).toHaveProperty(code);
    }
    for (const code of TAXONOMY_ERROR_CODES) {
      expect(es.taxonomy.errors).toHaveProperty(code);
      expect(en.taxonomy.errors).toHaveProperty(code);
    }
    for (const code of INCIDENT_ERROR_CODES) {
      expect(es.incident.errors).toHaveProperty(code);
      expect(en.incident.errors).toHaveProperty(code);
    }
  });

  it('los sets es/en coinciden (ni keys ausentes ni sobrantes)', () => {
    expect(esKeys.filter((key) => !enKeys.includes(key))).toEqual([]);
    expect(enKeys.filter((key) => !esKeys.includes(key))).toEqual([]);
  });

  it('ninguna hoja está vacía y los valores EN/ES difieren salvo el nombre propio', () => {
    const esLeaves = new Map(leafValues(es));
    const enLeaves = new Map(leafValues(en));
    for (const key of EXPECTED_KEYS) {
      const esValue = esLeaves.get(key);
      const enValue = enLeaves.get(key);
      expect(esValue, `valor ES para ${key}`).toBeTruthy();
      expect(enValue, `valor EN para ${key}`).toBeTruthy();
      // app.title es marca ("Fixedfy") en ambos idiomas; el resto debe traducirse.
      if (key !== 'app.title') {
        expect(esValue).not.toBe(enValue);
      }
    }
  });
});
