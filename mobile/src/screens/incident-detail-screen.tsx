import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  ActivityIndicator,
  Image,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';

import {
  attachmentDisplayName,
  attachmentIdOf,
  attachmentSizeLabel,
  attachmentTransfer,
  canCommentStatus,
  canUploadAttachments,
  formatIncidentDate,
  incidentCommentField,
  incidentStatusLabelKey,
  isPreviewableImage,
  isUnassignedDetail,
  ticketingErrorKey,
  timelineActionLabelKey,
  TicketingApiError,
  visibleLifecycleActions,
  type IncidentAttachment,
  type IncidentCommentItem,
  type IncidentTimelineEntry,
  type LifecycleActionDescriptor,
} from '@/features/ticketing';
import {
  useAddIncidentComment,
  useAssignIncident,
  useIncidentCapabilities,
  useIncidentDetail,
  useTransitionIncident,
  useUploadIncidentAttachment,
} from '@/features/ticketing/ticketing-queries';

import { RADIUS, SCREEN_COLORS, SPACING } from './theme';

/**
 * Detalle de la incidencia (spec 006 US-3 + spec 007 §7 / T6 + spec 008 §7 / T6)
 * en `app/tickets/[id].tsx`. Añade a la vista de 006: acciones de transición por
 * estado+rol (con confirmación), asignación (round-robin), conversación
 * (pública/interna), timeline read-only y la sección de ADJUNTOS (listado D4,
 * subida con picker del SDK D1/D2, preview de imágenes D5 y descarga a caché
 * privada con aviso).
 *
 * Seguridad (D2 anti-XSS, MASVS): la descripción, los comentarios, las entradas
 * del timeline y los NOMBRES de adjunto son texto CRUDO del contrato y se pintan
 * como <Text> de React Native — SIN WebView, SIN HTML, sin parseo. `<Text>` no
 * interpreta HTML: un `<script>...</script>` sale literal. El preview de
 * imágenes usa SOLO `<Image source={{uri: 'file://…'}}>` sobre la caché privada
 * (nunca un visor HTML). Cubierto por el guard estático
 * `ticketing-security.test.ts` y por tests de render.
 *
 * Autorización: la matriz D2 (estado+rol) gobierna SOLO el render (qué se
 * muestra). La app NUNCA autoriza: la barrera real es el backend (403/409/422
 * por código estable, traducidos por `incident.errors.*`). El `role` móvil se
 * deriva defensivamente y hoy es `null` (sin claim de rol) ⇒ render Agent-like
 * (limitación documentada en `ticketing-context.tsx`).
 */

export interface IncidentDetailScreenProps {
  readonly incidentId: string;
  /** true cuando la navegación vino del alta recién hecha (param `created`). */
  readonly justCreated?: boolean;
  readonly onBack?: () => void;
}

function DetailRow({
  labelKey,
  value,
  fallbackKey,
  testId,
}: {
  readonly labelKey: string;
  readonly value: string | null | undefined;
  readonly fallbackKey: string;
  readonly testId: string;
}) {
  const { t } = useTranslation();
  const shown = typeof value === 'string' && value.trim() !== '' ? value : t(fallbackKey);
  return (
    <View style={styles.row}>
      <Text style={styles.rowLabel}>{t(labelKey)}</Text>
      <Text style={styles.rowValue} testID={testId}>
        {shown}
      </Text>
    </View>
  );
}

/** Traduce un fallo de mutación a su clave i18n (nunca texto del servidor). */
function errorKeyFor(cause: unknown): string {
  return cause instanceof TicketingApiError ? ticketingErrorKey(cause.code) : 'incident.errors.Unknown';
}

/** Clave de la acción (testID estable): una por descriptor, sin `any`. */
function actionTestId(action: LifecycleActionDescriptor['action']): string {
  return `transition-${action}`;
}

export function IncidentDetailScreen({
  incidentId,
  justCreated = false,
  onBack,
}: IncidentDetailScreenProps) {
  const { t } = useTranslation();
  const { status, data, error } = useIncidentDetail(incidentId);
  const { role, canAssign, canCommentInternal } = useIncidentCapabilities();
  const transition = useTransitionIncident(incidentId);
  const assign = useAssignIncident(incidentId);
  const addComment = useAddIncidentComment(incidentId);
  const upload = useUploadIncidentAttachment(incidentId);

  const [noticeDismissed, setNoticeDismissed] = useState(false);
  // Acción pendiente de confirmación (transición): la UI confirma antes de mutar.
  const [pendingAction, setPendingAction] = useState<LifecycleActionDescriptor | null>(null);
  // Clave i18n del último error de acción (transición/asignación), o `null`.
  const [actionErrorKey, setActionErrorKey] = useState<string | null>(null);
  const [actionBusy, setActionBusy] = useState(false);

  const [commentText, setCommentText] = useState('');
  const [commentInternal, setCommentInternal] = useState(false);
  const [commentErrorKey, setCommentErrorKey] = useState<string | null>(null);

  // ── Adjuntos (spec 008) ────────────────────────────────────────────────────
  // Clave i18n del último fallo de subida/descarga (nunca texto del servidor).
  const [attachmentErrorKey, setAttachmentErrorKey] = useState<string | null>(null);
  // Nombre cacheado del último guardado (aviso `attachment-saved`; se interpola
  // como parámetro de t(), nunca como contenido interpretado).
  const [savedNoticeName, setSavedNoticeName] = useState<string | null>(null);
  // Descarga/preview en curso (el botón se autoinvalida; la subida usa `pending`).
  const [transferBusy, setTransferBusy] = useState(false);
  // Preview abierto: índice de la fila + `file://` ya resuelto en caché privada.
  const [preview, setPreview] = useState<{ readonly index: number; readonly uri: string } | null>(
    null,
  );

  const showNotice = justCreated && noticeDismissed === false;
  const busy = actionBusy || transition.pending || assign.pending || addComment.pending;

  const runTransition = useCallback(
    async (descriptor: LifecycleActionDescriptor): Promise<void> => {
      setPendingAction(null);
      setActionErrorKey(null);
      setActionBusy(true);
      try {
        await transition.mutate(descriptor.target);
      } catch (cause) {
        setActionErrorKey(errorKeyFor(cause));
      } finally {
        setActionBusy(false);
      }
    },
    [transition],
  );

  const runAutoAssign = useCallback(async (): Promise<void> => {
    setActionErrorKey(null);
    setActionBusy(true);
    try {
      await assign.mutate({ mode: 'auto' });
    } catch (cause) {
      setActionErrorKey(errorKeyFor(cause));
    } finally {
      setActionBusy(false);
    }
  }, [assign]);

  const submitComment = useCallback(async (): Promise<void> => {
    const parsed = incidentCommentField.safeParse(commentText);
    if (!parsed.success) {
      // Mensaje de forma = CLAVE i18n (zod emite claves, no texto).
      setCommentErrorKey(parsed.error.issues[0]?.message ?? 'incident.comment.empty');
      return;
    }
    setCommentErrorKey(null);
    setActionBusy(true);
    try {
      await addComment.mutate({ body: commentText, isInternal: commentInternal });
      setCommentText('');
      setCommentInternal(false);
    } catch (cause) {
      setCommentErrorKey(errorKeyFor(cause));
    } finally {
      setActionBusy(false);
    }
  }, [addComment, commentText, commentInternal]);

  /**
   * Picker del sistema → mutación de subida (spec 008 US-1). `null` = el
   * usuario canceló: ni tráfico ni mensaje. Los pre-guards locales del transfer
   * (`Attachment.*` con status 0) y los errores del backend (403/409/413/415/
   * 422/404) se traducen por código vía `incident.errors.*`.
   */
  const submitUpload = useCallback(async (): Promise<void> => {
    setAttachmentErrorKey(null);
    try {
      const input = await attachmentTransfer.pickAttachment();
      if (input === null) {
        return;
      }
      await upload.mutate(input);
    } catch (cause) {
      setAttachmentErrorKey(errorKeyFor(cause));
    }
  }, [upload]);

  /**
   * Descarga autenticada (`GET /{id}/attachments/{attachmentId}`, Enmienda 1) y
   * guardado en la caché privada. Devuelve el `file://` para el preview o
   * `null` si falló (error ya mapeado). El aviso `attachment-saved` se muestra
   * en ambos usos: compartir fuera de la app está fuera de alcance MVP (008 §1).
   */
  const saveToCache = useCallback(
    async (attachment: IncidentAttachment): Promise<string | null> => {
      setAttachmentErrorKey(null);
      setTransferBusy(true);
      try {
        const saved = await attachmentTransfer.saveToCache(incidentId, attachment);
        setSavedNoticeName(saved.fileName);
        return saved.uri;
      } catch (cause) {
        setAttachmentErrorKey(errorKeyFor(cause));
        return null;
      } finally {
        setTransferBusy(false);
      }
    },
    [incidentId],
  );

  /** Toggle del preview de imagen (D5): abrir ⇒ caché privada + `<Image file://>`. */
  const togglePreview = useCallback(
    async (attachment: IncidentAttachment, index: number): Promise<void> => {
      if (preview !== null && preview.index === index) {
        setPreview(null);
        return;
      }
      const uri = await saveToCache(attachment);
      setPreview(uri === null ? null : { index, uri });
    },
    [preview, saveToCache],
  );

  const actions = data === null ? [] : visibleLifecycleActions(data.status, role);
  const detailAttachments: readonly IncidentAttachment[] = data?.attachments ?? [];
  const detailComments: readonly IncidentCommentItem[] = data?.comments ?? [];
  const detailTimeline: readonly IncidentTimelineEntry[] = data?.timeline ?? [];
  const assigneeEmail = data?.['assigned-to-email'];
  const unassigned = data !== null && isUnassignedDetail(assigneeEmail);
  const statusValue = data?.status;
  const canComment = data !== null && canCommentStatus(statusValue);
  const showAssign = data !== null && canAssign && unassigned && statusValue !== 'Closed';
  // D2 (008): en `Closed` la subida es 409 seguro → el botón no se ofrece. La
  // autoridad del permiso (`Incident:Comment`, D1) sigue siendo el backend (403).
  const canUpload = data !== null && canUploadAttachments(statusValue);
  const attachmentBusy = upload.pending || transferBusy;

  return (
    <ScrollView
      style={styles.container}
      contentContainerStyle={styles.content}
      testID="incident-detail-screen"
    >
      <Text style={styles.header} accessibilityRole="header">
        {t('incident.detail.heading')}
      </Text>

      {showNotice && (
        <View
          style={styles.notice}
          accessibilityRole="status"
          accessibilityLiveRegion="polite"
          testID="incident-created-banner"
        >
          <Text style={styles.noticeText}>{t('incident.created')}</Text>
          <Pressable
            testID="incident-created-dismiss"
            accessibilityRole="button"
            accessibilityLabel={t('incident.createdDismiss')}
            onPress={() => {
              setNoticeDismissed(true);
            }}
            hitSlop={8}
          >
            <Text style={styles.noticeDismiss}>{t('incident.createdDismiss')}</Text>
          </Pressable>
        </View>
      )}

      {status === 'loading' && data === null && (
        <View style={styles.loading} testID="incident-detail-loading">
          <ActivityIndicator color={SCREEN_COLORS.primary} />
          <Text style={styles.loadingText}>{t('common.loading')}</Text>
        </View>
      )}

      {status === 'error' && error !== null && (
        <View style={styles.alert} accessibilityRole="alert" testID="incident-detail-error">
          <Text style={styles.alertText}>{t(ticketingErrorKey(error.code))}</Text>
          <Pressable
            testID="incident-detail-back"
            accessibilityRole="button"
            accessibilityLabel={t('incident.detail.back')}
            onPress={() => {
              onBack?.();
            }}
            style={({ pressed }) => [styles.secondaryButton, pressed && styles.pressed]}
          >
            <Text style={styles.secondaryButtonText}>{t('incident.detail.back')}</Text>
          </Pressable>
        </View>
      )}

      {data !== null && (
        <>
          <Text style={styles.title} testID="incident-title">
            {data.title ?? t('incident.unknownTitle')}
          </Text>
          <DetailRow
            labelKey="incident.list.columns.reference"
            value={data.reference}
            fallbackKey="incident.unknownReference"
            testId="incident-reference"
          />
          <View style={styles.row}>
            <Text style={styles.rowLabel}>{t('incident.list.columns.status')}</Text>
            <Text style={styles.chip} testID="incident-status">
              {t(incidentStatusLabelKey(statusValue))}
            </Text>
          </View>
          <DetailRow
            labelKey="incident.list.columns.category"
            value={data['category-name']}
            fallbackKey="incident.unknownCategory"
            testId="incident-category"
          />
          <DetailRow
            labelKey="incident.list.columns.priority"
            value={data['priority-name']}
            fallbackKey="incident.unknownPriority"
            testId="incident-priority"
          />
          <DetailRow
            labelKey="incident.detail.reporter"
            value={data['created-by-email']}
            fallbackKey="incident.unknownReporter"
            testId="incident-reporter"
          />
          {/* Asignado (spec 007). Señal canónica del DETALLE: `assigned-to-email`
              `null` = sin asignar (distinto de la lista, que serializa `""`);
              `''` = asignado con email no resoluble (aún asignado). `DetailRow`
              degrada ambos casos al fallback sin pintar el literal crudo. */}
          <DetailRow
            labelKey="incident.assign.assignedTo"
            value={assigneeEmail}
            fallbackKey="incident.assign.unassigned"
            testId="incident-assignee"
          />
          <DetailRow
            labelKey="incident.list.columns.created"
            value={formatIncidentDate(data['created-at'])}
            fallbackKey="incident.unknownDate"
            testId="incident-created"
          />
          <DetailRow
            labelKey="incident.detail.updated"
            value={data['updated-at'] == null ? null : formatIncidentDate(data['updated-at'])}
            fallbackKey="incident.detail.notUpdated"
            testId="incident-updated"
          />

          <View style={styles.descriptionBlock}>
            <Text style={styles.rowLabel}>{t('incident.detail.description')}</Text>
            {/*
              D2 (anti-XSS): el Markdown crudo se renderiza como string plano de
              RN. `<Text>` no interpreta HTML ni ejecuta nada: un payload tipo
              `<script>alert(1)</script>` sale literal en pantalla. PROHIBIDO
              sustituir por WebView / dangerouslySetInnerHTML / render Markdown
              sin saneado (eso exige DOMPurify y se decide en 011).
            */}
            <Text style={styles.description} testID="incident-description">
              {data.description ?? ''}
            </Text>
          </View>

          {/* ── Adjuntos (spec 008 US-1/US-2/US-3) ─────────────────────────── */}
          <View style={styles.section} testID="attachments-section">
            <Text style={styles.sectionHeading} accessibilityRole="header">
              {t('incident.attachment.heading')}
            </Text>

            {canUpload && (
              <Pressable
                testID="attachment-add"
                accessibilityRole="button"
                accessibilityLabel={t(
                  upload.pending ? 'incident.attachment.uploading' : 'incident.attachment.add',
                )}
                accessibilityState={{ disabled: busy || attachmentBusy }}
                disabled={busy || attachmentBusy}
                onPress={() => {
                  void submitUpload();
                }}
                style={({ pressed }) => [
                  styles.primaryButton,
                  (busy || attachmentBusy) && styles.buttonDisabled,
                  pressed && !(busy || attachmentBusy) && styles.pressed,
                ]}
              >
                <Text style={styles.primaryButtonText}>
                  {t(upload.pending ? 'incident.attachment.uploading' : 'incident.attachment.add')}
                </Text>
              </Pressable>
            )}

            {detailAttachments.length === 0 ? (
              <Text style={styles.emptyText} testID="attachments-empty">
                {t('incident.attachment.none')}
              </Text>
            ) : (
              detailAttachments.map((attachment, index) => {
                const key = attachmentIdOf(attachment);
                const name = attachmentDisplayName(attachment);
                const sizeLabel = attachmentSizeLabel(attachment['size-bytes']);
                const rawType = attachment['content-type'];
                const contentType = typeof rawType === 'string' ? rawType.trim() : '';
                const rawUploader = attachment['uploaded-by-email'];
                const uploader = typeof rawUploader === 'string' ? rawUploader.trim() : '';
                const metaParts: string[] = [];
                if (sizeLabel !== null) {
                  metaParts.push(`${t('incident.attachment.size')}: ${sizeLabel}`);
                }
                if (contentType !== '') {
                  metaParts.push(`${t('incident.attachment.type')}: ${contentType}`);
                }
                const previewOpen = preview !== null && preview.index === index;
                return (
                  <View
                    key={key !== '' ? key : `attachment-${String(index)}`}
                    style={styles.attachmentCard}
                  >
                    {/* D2 anti-XSS (008): el nombre saneado (D8) se pinta como
                        TEXTO PLANO; nunca como atributo interpretado. */}
                    <Text
                      style={styles.attachmentName}
                      numberOfLines={1}
                      accessibilityLabel={t('incident.attachment.name')}
                      testID={`attachment-name-${String(index)}`}
                    >
                      {name !== '' ? name : t('incident.attachment.unknownName')}
                    </Text>
                    <Text style={styles.attachmentMeta} testID={`attachment-meta-${String(index)}`}>
                      {metaParts.join(' · ')}
                    </Text>
                    {uploader !== '' && (
                      <Text style={styles.attachmentMeta} testID={`attachment-by-${String(index)}`}>
                        {`${t('incident.attachment.by')}: ${uploader}`}
                      </Text>
                    )}
                    <View style={styles.attachmentActions}>
                      {isPreviewableImage(attachment) && (
                        <Pressable
                          testID={`attachment-preview-${String(index)}`}
                          accessibilityRole="button"
                          accessibilityLabel={t(
                            previewOpen ? 'incident.attachment.closePreview' : 'incident.attachment.preview',
                          )}
                          accessibilityState={{ disabled: busy || attachmentBusy }}
                          disabled={busy || attachmentBusy}
                          onPress={() => {
                            void togglePreview(attachment, index);
                          }}
                          style={({ pressed }) => [
                            styles.smallButton,
                            (busy || attachmentBusy) && styles.buttonDisabled,
                            pressed && !(busy || attachmentBusy) && styles.pressed,
                          ]}
                        >
                          <Text style={styles.smallButtonText}>
                            {t(
                              previewOpen
                                ? 'incident.attachment.closePreview'
                                : 'incident.attachment.preview',
                            )}
                          </Text>
                        </Pressable>
                      )}
                      <Pressable
                        testID={`attachment-download-${String(index)}`}
                        accessibilityRole="button"
                        accessibilityLabel={t('incident.attachment.download')}
                        accessibilityState={{ disabled: busy || attachmentBusy }}
                        disabled={busy || attachmentBusy}
                        onPress={() => {
                          void saveToCache(attachment);
                        }}
                        style={({ pressed }) => [
                          styles.smallButton,
                          (busy || attachmentBusy) && styles.buttonDisabled,
                          pressed && !(busy || attachmentBusy) && styles.pressed,
                        ]}
                      >
                        <Text style={styles.smallButtonText}>{t('incident.attachment.download')}</Text>
                      </Pressable>
                    </View>
                    {/* D5 (008): preview SOLO de imágenes seguras, desde la
                        caché privada (`file://`), con <Image> nativo — sin
                        WebView ni visor HTML. */}
                    {previewOpen && preview !== null && (
                      <Image
                        testID={`preview-image-${String(index)}`}
                        source={{ uri: preview.uri }}
                        style={styles.previewImage}
                        resizeMode="contain"
                        accessibilityLabel={t('incident.attachment.preview')}
                      />
                    )}
                  </View>
                );
              })
            )}

            {savedNoticeName !== null && (
              <View
                style={styles.notice}
                accessibilityRole="status"
                accessibilityLiveRegion="polite"
                testID="attachment-saved"
              >
                <Text style={styles.noticeText}>
                  {t('incident.attachment.downloaded', { name: savedNoticeName })}
                </Text>
              </View>
            )}

            {attachmentErrorKey !== null && (
              <View style={styles.alert} accessibilityRole="alert" testID="attachment-error">
                <Text style={styles.alertText}>{t(attachmentErrorKey)}</Text>
              </View>
            )}
          </View>

          {/* ── Acciones de ciclo de vida (transición + asignación) ───────── */}
          {(actions.length > 0 || showAssign) && (
            <View style={styles.section} testID="incident-actions">
              <Text style={styles.sectionHeading} accessibilityRole="header">
                {t('incident.transition.heading')}
              </Text>

              {showAssign && (
                <Pressable
                  testID="assign-auto"
                  accessibilityRole="button"
                  accessibilityLabel={t('incident.assign.auto')}
                  accessibilityState={{ disabled: busy }}
                  disabled={busy}
                  onPress={() => {
                    void runAutoAssign();
                  }}
                  style={({ pressed }) => [
                    styles.primaryButton,
                    busy && styles.buttonDisabled,
                    pressed && !busy && styles.pressed,
                  ]}
                >
                  <Text style={styles.primaryButtonText}>{t('incident.assign.auto')}</Text>
                </Pressable>
              )}

              {actions.map((descriptor) => (
                <Pressable
                  key={descriptor.action}
                  testID={actionTestId(descriptor.action)}
                  accessibilityRole="button"
                  accessibilityLabel={t(descriptor.labelKey)}
                  accessibilityState={{ disabled: busy }}
                  disabled={busy}
                  onPress={() => {
                    setActionErrorKey(null);
                    setPendingAction(descriptor);
                  }}
                  style={({ pressed }) => [
                    styles.primaryButton,
                    busy && styles.buttonDisabled,
                    pressed && !busy && styles.pressed,
                  ]}
                >
                  <Text style={styles.primaryButtonText}>{t(descriptor.labelKey)}</Text>
                </Pressable>
              ))}

              {pendingAction !== null && (
                <View
                  style={styles.confirm}
                  accessibilityRole="alert"
                  accessibilityLiveRegion="polite"
                  testID="action-confirm"
                >
                  <Text style={styles.confirmText}>
                    {t('incident.transition.confirm', {
                      action: t(pendingAction.labelKey),
                    })}
                  </Text>
                  <View style={styles.confirmButtons}>
                    <Pressable
                      testID="action-confirm-yes"
                      accessibilityRole="button"
                      accessibilityLabel={t('incident.transition.confirmYes')}
                      onPress={() => {
                        void runTransition(pendingAction);
                      }}
                      style={({ pressed }) => [styles.smallButton, pressed && styles.pressed]}
                    >
                      <Text style={styles.smallButtonText}>{t('incident.transition.confirmYes')}</Text>
                    </Pressable>
                    <Pressable
                      testID="action-confirm-no"
                      accessibilityRole="button"
                      accessibilityLabel={t('incident.transition.confirmNo')}
                      onPress={() => {
                        setPendingAction(null);
                      }}
                      style={({ pressed }) => [styles.smallButton, pressed && styles.pressed]}
                    >
                      <Text style={styles.smallButtonText}>{t('incident.transition.confirmNo')}</Text>
                    </Pressable>
                  </View>
                </View>
              )}

              {actionErrorKey !== null && (
                <View style={styles.alert} accessibilityRole="alert" testID="action-error">
                  <Text style={styles.alertText}>{t(actionErrorKey)}</Text>
                </View>
              )}
            </View>
          )}

          {/* ── Conversación (comentarios) ─────────────────────────────────── */}
          <View style={styles.section} testID="comments-section">
            <Text style={styles.sectionHeading} accessibilityRole="header">
              {t('incident.comment.heading')}
            </Text>

            {detailComments.length === 0 ? (
              <Text style={styles.emptyText} testID="comments-empty">
                {t('incident.comment.none')}
              </Text>
            ) : (
              detailComments.map((item, index) => {
                const isInternal = item['is-internal'] === true;
                const author = item['author-email'] ?? '';
                return (
                  <View key={item.id ?? `comment-${String(index)}`} style={styles.commentCard}>
                    <View style={styles.commentMeta}>
                      <Text style={styles.commentAuthor} numberOfLines={1} testID={`comment-author-${String(index)}`}>
                        {author !== '' ? author : t('incident.unknownReporter')}
                      </Text>
                      {isInternal && (
                        <Text style={styles.internalBadge} testID={`comment-internal-badge-${String(index)}`}>
                          {t('incident.comment.internalBadge')}
                        </Text>
                      )}
                      <Text style={styles.commentDate} testID={`comment-date-${String(index)}`}>
                        {formatIncidentDate(item['created-at']) ?? t('incident.unknownDate')}
                      </Text>
                    </View>
                    {/* D2 anti-XSS: cuerpo del comentario como TEXTO PLANO (sin
                        WebView / sin HTML / sin render Markdown). */}
                    <Text style={styles.commentBody} testID={`comment-body-${String(index)}`}>
                      {item.body ?? ''}
                    </Text>
                  </View>
                );
              })
            )}

            {canComment && (
              <View style={styles.composer}>
                <Text style={styles.rowLabel}>{t('incident.comment.new')}</Text>
                <TextInput
                  testID="comment-input"
                  value={commentText}
                  onChangeText={setCommentText}
                  multiline
                  accessibilityLabel={t('incident.comment.new')}
                  placeholder={t('incident.comment.placeholder')}
                  placeholderTextColor={SCREEN_COLORS.textMuted}
                  style={styles.input}
                />
                {commentErrorKey !== null && (
                  <Text style={styles.fieldError} testID="comment-error">
                    {t(commentErrorKey)}
                  </Text>
                )}
                <View style={styles.composerFooter}>
                  {canCommentInternal ? (
                    <Pressable
                      testID="comment-internal-toggle"
                      accessibilityRole="checkbox"
                      accessibilityState={{ checked: commentInternal }}
                      onPress={() => {
                        setCommentInternal((current) => !current);
                      }}
                      style={({ pressed }) => [styles.checkbox, pressed && styles.pressed]}
                    >
                      <Text style={styles.checkboxText}>
                        {commentInternal ? '☑' : '☐'} {t('incident.comment.internalLabel')}
                      </Text>
                    </Pressable>
                  ) : null}
                  <Pressable
                    testID="comment-submit"
                    accessibilityRole="button"
                    accessibilityLabel={t('incident.comment.submit')}
                    accessibilityState={{ disabled: busy }}
                    disabled={busy}
                    onPress={() => {
                      void submitComment();
                    }}
                    style={({ pressed }) => [
                      styles.smallButton,
                      styles.composerSubmit,
                      busy && styles.buttonDisabled,
                      pressed && !busy && styles.pressed,
                    ]}
                  >
                    <Text style={styles.composerSubmitText}>{t('incident.comment.submit')}</Text>
                  </Pressable>
                </View>
              </View>
            )}
          </View>

          {/* ── Timeline (proyección del AuditLog, D4 — read-only) ─────────── */}
          <View style={styles.section} testID="timeline-section">
            <Text style={styles.sectionHeading} accessibilityRole="header">
              {t('incident.timeline.heading')}
            </Text>
            {detailTimeline.length === 0 ? (
              <Text style={styles.emptyText} testID="timeline-empty">
                {t('incident.timeline.empty')}
              </Text>
            ) : (
              detailTimeline.map((entry, index) => {
                const actor = entry['actor-email'] ?? '';
                return (
                  <View key={`timeline-${String(index)}`} style={styles.timelineItem}>
                    <Text style={styles.timelineMeta} testID={`timeline-meta-${String(index)}`}>
                      {formatIncidentDate(entry.at) ?? t('incident.unknownDate')} ·{' '}
                      {t(timelineActionLabelKey(entry.action))}
                      {actor !== '' ? ` · ${actor}` : ''}
                    </Text>
                    {/* D2 anti-XSS: `summary` del contrato como TEXTO PLANO. */}
                    <Text style={styles.timelineSummary} testID={`timeline-summary-${String(index)}`}>
                      {entry.summary ?? ''}
                    </Text>
                  </View>
                );
              })
            )}
          </View>
        </>
      )}

      <Pressable
        testID="incident-detail-return"
        accessibilityRole="button"
        accessibilityLabel={t('incident.detail.back')}
        onPress={() => {
          onBack?.();
        }}
        style={({ pressed }) => [styles.secondaryButton, pressed && styles.pressed]}
      >
        <Text style={styles.secondaryButtonText}>{t('incident.detail.back')}</Text>
      </Pressable>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: SCREEN_COLORS.background,
  },
  content: {
    padding: SPACING.xl,
    gap: SPACING.md,
  },
  header: {
    fontSize: 22,
    fontWeight: '700',
    color: SCREEN_COLORS.textPrimary,
  },
  title: {
    fontSize: 18,
    fontWeight: '600',
    color: SCREEN_COLORS.textPrimary,
  },
  notice: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    backgroundColor: SCREEN_COLORS.successBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.xs,
  },
  noticeText: {
    color: SCREEN_COLORS.successText,
    fontSize: 14,
    fontWeight: '600',
  },
  noticeDismiss: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 13,
  },
  loading: {
    alignItems: 'center',
    gap: SPACING.sm,
    paddingVertical: SPACING.xl,
  },
  loadingText: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 14,
  },
  alert: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.dangerBorder,
    backgroundColor: SCREEN_COLORS.dangerBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.sm,
  },
  alertText: {
    color: SCREEN_COLORS.dangerText,
    fontSize: 14,
  },
  row: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    gap: SPACING.md,
    paddingVertical: SPACING.xs,
  },
  rowLabel: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 13,
    fontWeight: '600',
  },
  rowValue: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    flexShrink: 1,
    textAlign: 'right',
  },
  chip: {
    backgroundColor: SCREEN_COLORS.chipBackground,
    color: SCREEN_COLORS.chipText,
    fontSize: 13,
    fontWeight: '600',
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.sm,
    paddingVertical: 2,
    overflow: 'hidden',
  },
  descriptionBlock: {
    gap: SPACING.sm,
    marginTop: SPACING.sm,
    borderTopWidth: 1,
    borderTopColor: SCREEN_COLORS.border,
    paddingTop: SPACING.md,
  },
  description: {
    color: SCREEN_COLORS.textPrimary,
    fontSize: 15,
    lineHeight: 22,
  },
  section: {
    gap: SPACING.sm,
    marginTop: SPACING.sm,
    borderTopWidth: 1,
    borderTopColor: SCREEN_COLORS.border,
    paddingTop: SPACING.md,
  },
  sectionHeading: {
    color: SCREEN_COLORS.textPrimary,
    fontSize: 16,
    fontWeight: '700',
  },
  emptyText: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 14,
  },
  primaryButton: {
    borderRadius: RADIUS,
    backgroundColor: SCREEN_COLORS.primary,
    paddingVertical: 12,
    paddingHorizontal: SPACING.lg,
    alignItems: 'center',
    minHeight: 48,
    justifyContent: 'center',
  },
  primaryButtonText: {
    color: SCREEN_COLORS.onPrimary,
    fontSize: 15,
    fontWeight: '700',
  },
  buttonDisabled: {
    opacity: 0.5,
  },
  secondaryButton: {
    marginTop: SPACING.md,
    borderRadius: RADIUS,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    paddingVertical: 12,
    alignItems: 'center',
    minHeight: 48,
    justifyContent: 'center',
  },
  secondaryButtonText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    fontWeight: '600',
  },
  confirm: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.warningBorder,
    backgroundColor: SCREEN_COLORS.warningBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.sm,
  },
  confirmText: {
    color: SCREEN_COLORS.warningText,
    fontSize: 14,
  },
  confirmButtons: {
    flexDirection: 'row',
    gap: SPACING.sm,
  },
  smallButton: {
    borderRadius: RADIUS,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    paddingVertical: SPACING.sm,
    paddingHorizontal: SPACING.md,
    minHeight: 44,
    justifyContent: 'center',
    alignItems: 'center',
  },
  smallButtonText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 14,
    fontWeight: '600',
  },
  composer: {
    gap: SPACING.sm,
    marginTop: SPACING.sm,
  },
  input: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    backgroundColor: SCREEN_COLORS.surface,
    color: SCREEN_COLORS.textPrimary,
    minHeight: 88,
    paddingHorizontal: SPACING.md,
    paddingVertical: SPACING.sm,
    textAlignVertical: 'top',
    fontSize: 15,
  },
  fieldError: {
    color: SCREEN_COLORS.dangerTextSoft,
    fontSize: 13,
  },
  composerFooter: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    gap: SPACING.sm,
  },
  checkbox: {
    paddingVertical: SPACING.xs,
  },
  checkboxText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 14,
  },
  composerSubmit: {
    backgroundColor: SCREEN_COLORS.primary,
    borderColor: SCREEN_COLORS.primary,
  },
  composerSubmitText: {
    color: SCREEN_COLORS.onPrimary,
    fontSize: 14,
    fontWeight: '700',
  },
  commentCard: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.xs,
  },
  commentMeta: {
    flexDirection: 'row',
    alignItems: 'center',
    gap: SPACING.sm,
    flexWrap: 'wrap',
  },
  commentAuthor: {
    color: SCREEN_COLORS.textPrimary,
    fontSize: 13,
    fontWeight: '600',
    flexShrink: 1,
  },
  internalBadge: {
    backgroundColor: SCREEN_COLORS.chipBackground,
    color: SCREEN_COLORS.chipText,
    fontSize: 11,
    fontWeight: '700',
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.sm,
    paddingVertical: 1,
    overflow: 'hidden',
  },
  commentDate: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 12,
  },
  commentBody: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    lineHeight: 22,
  },
  attachmentCard: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.xs,
  },
  attachmentName: {
    color: SCREEN_COLORS.textPrimary,
    fontSize: 14,
    fontWeight: '600',
    flexShrink: 1,
  },
  attachmentMeta: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 12,
  },
  attachmentActions: {
    flexDirection: 'row',
    gap: SPACING.sm,
    flexWrap: 'wrap',
  },
  previewImage: {
    width: '100%',
    height: 240,
    borderRadius: RADIUS,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    backgroundColor: SCREEN_COLORS.surface,
  },
  timelineItem: {
    borderLeftWidth: 2,
    borderLeftColor: SCREEN_COLORS.border,
    paddingLeft: SPACING.md,
    gap: 2,
  },
  timelineMeta: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 12,
  },
  timelineSummary: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 14,
  },
  pressed: {
    opacity: 0.9,
  },
});
