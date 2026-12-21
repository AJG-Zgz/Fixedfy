import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ChangeEvent } from 'react';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { incidentsApi, type IncidentAttachmentItem } from '../api/incidents-api';
import { attachmentUploadErrorKey } from '../api/incidents-errors';
import { useUploadIncidentAttachment } from '../hooks/use-incidents';
import { formatIncidentDateTime } from '../lib/incident-form';
import {
  formatAttachmentSize,
  isSafeImageContentType,
  saveAttachmentBlob,
} from '../lib/incident-attachments';

/**
 * Sección «Adjuntos» del detalle (spec 008 §6, US-1…US-3, tarea T5 web).
 *
 * - Listado del cuerpo canónico del detalle (`attachments`, DESC por creación —
 *   la UI respeta el orden de entrega, patrón 005/007: no reordena). Nombres y
 *   emails viajan como TEXTO PLANO (interpolación JSX; cero
 *   `dangerouslySetInnerHTML`): un `<script>` en el file-name se pinta literal.
 *   `storageKey` NO existe en el contrato (Enmienda 1): la descarga va por
 *   `attachmentId` vía la capa API autenticada.
 * - Subida: input file oculto + botón visible (el botón es la affordance de
 *   teclado/ratón; el input conserva su label accesible). Se renderiza SOLO si
 *   el caller puede comentar (capacidades 007) y estado ≠ Closed (D2): render
 *   condicionado, NUNCA autorización — el backend revalida (403 `UploadForbidden`
 *   / 409 / 413 / 415 / 422 / 403 `QuotaExceeded`, traducidos por código).
 *   Sin reglas de forma client-side de tipo/tamaño: D3 vive en Application.
 * - Preview SOLO de imágenes seguras (D5: png/jpeg/gif/webp): fetch autenticado
 *   → `URL.createObjectURL(blob)` → `<img alt>`; la object-URL se revoca al
 *   desmontar (limpieza del efecto). Nada de URLs públicas ni de inline de
 *   documentos/zip (anti-XSS por construcción).
 * - Descarga del resto (y también de las imágenes): blob → `<a download>`
 *   temporal con revoke diferido (patrón privacy, reimplementado en el feature).
 */

interface IncidentAttachmentsSectionProps {
  readonly incidentId: string;
  /** `attachments` del detalle 200 (008 US-3); indefinido = contrato defensivo. */
  readonly attachments: readonly IncidentAttachmentItem[] | undefined;
  /**
   * Puede subir (UX): capacidades asentadas + `Incident:Comment` presuntivo +
   * estado ≠ Closed. Lo calcula la página con el mismo gate del formulario de
   * comentario (007 D8 / 008 D2); la autoridad es el backend por petición.
   */
  readonly canUpload: boolean;
}

type PreviewState = 'loading' | 'ready' | 'error';

interface AttachmentPreviewProps {
  readonly incidentId: string;
  readonly attachmentId: string;
  readonly fileName: string;
}

/** Miniatura en línea de una imagen segura del contrato (blob autenticado). */
function AttachmentPreview({ incidentId, attachmentId, fileName }: AttachmentPreviewProps) {
  const { t } = useTranslation();
  const [state, setState] = useState<PreviewState>('loading');
  const [objectUrl, setObjectUrl] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    let createdUrl: string | null = null;
    setState('loading');
    void incidentsApi
      .downloadIncidentAttachment(incidentId, attachmentId)
      .then((blob) => {
        if (cancelled) {
          return;
        }
        createdUrl = URL.createObjectURL(blob);
        setObjectUrl(createdUrl);
        setState('ready');
      })
      .catch(() => {
        // 404 uniforme sin oráculo (US-2): sin detalle técnico — mensaje plano.
        if (!cancelled) {
          setState('error');
        }
      });
    return () => {
      cancelled = true;
      if (createdUrl !== null) {
        URL.revokeObjectURL(createdUrl);
      }
    };
  }, [incidentId, attachmentId]);

  if (state === 'loading') {
    return (
      <p className="incident-attachments__status" data-testid={`incident-attachment-${attachmentId}-preview-loading`}>
        {t('incident.attachment.previewLoading')}
      </p>
    );
  }
  if (state === 'error') {
    return (
      <p className="incident-attachments__status" role="status" data-testid={`incident-attachment-${attachmentId}-preview-failed`}>
        {t('incident.attachment.previewFailed')}
      </p>
    );
  }
  return (
    // El alt describe la FUNCIÓN (vista previa) con el nombre plano del
    // fichero; el blob solo se muestra si el content-type CANÓNICO es una
    // imagen de la allowlist D5 (`isSafeImageContentType`).
    <img
      className="incident-attachment__preview"
      src={objectUrl ?? ''}
      alt={t('incident.attachment.preview', { name: fileName })}
      data-testid={`incident-attachment-${attachmentId}-preview`}
    />
  );
}

export function IncidentAttachmentsSection({
  incidentId,
  attachments,
  canUpload,
}: IncidentAttachmentsSectionProps) {
  const { t, i18n } = useTranslation();
  const upload = useUploadIncidentAttachment();
  const [uploadErrorCode, setUploadErrorCode] = useState<string | null>(null);
  const [failedDownloadIds, setFailedDownloadIds] = useState<ReadonlySet<string>>(
    () => new Set<string>(),
  );
  const fileInputRef = useRef<HTMLInputElement>(null);
  const alertRef = useRef<HTMLDivElement>(null);

  // Foco del panel de error al aparecer (patrón `IncidentCommentForm`:
  // WCAG 4.1.3 — el aviso llega al lector de pantalla y al teclado).
  useEffect(() => {
    if (uploadErrorCode !== null) {
      alertRef.current?.focus();
    }
  }, [uploadErrorCode]);

  const items = attachments ?? [];

  const onFileSelected = async (event: ChangeEvent<HTMLInputElement>): Promise<void> => {
    const file = event.target.files?.[0];
    // Limpia la selección YA: permite volver a elegir el mismo fichero tras un
    // error sin que el `change` quede mudo.
    event.target.value = '';
    if (file === undefined) {
      return;
    }
    setUploadErrorCode(null);
    try {
      await upload.mutateAsync({ id: incidentId, file });
    } catch (cause) {
      setUploadErrorCode(toAuthApiError(cause).code);
    }
  };

  const onDownload = async (attachmentId: string, fileName: string): Promise<void> => {
    try {
      const blob = await incidentsApi.downloadIncidentAttachment(incidentId, attachmentId);
      saveAttachmentBlob(blob, fileName);
      setFailedDownloadIds((previous) => {
        if (!previous.has(attachmentId)) {
          return previous;
        }
        const next = new Set(previous);
        next.delete(attachmentId);
        return next;
      });
    } catch {
      setFailedDownloadIds((previous) => new Set(previous).add(attachmentId));
    }
  };

  return (
    <section
      className="incident-section incident-attachments"
      aria-labelledby="incident-attachments-heading"
      aria-busy={upload.isPending}
      data-testid="incident-attachments"
    >
      <h3 id="incident-attachments-heading">{t('incident.attachment.heading')}</h3>

      {uploadErrorCode !== null && (
        <div
          ref={alertRef}
          tabIndex={-1}
          className="alert alert--danger"
          role="alert"
          aria-live="assertive"
          data-testid="incident-attachment-upload-error"
        >
          <p>{t(attachmentUploadErrorKey(uploadErrorCode))}</p>
        </div>
      )}

      {items.length === 0 ? (
        <p className="incident-attachments__empty" data-testid="incident-attachments-empty">
          {t('incident.attachment.empty')}
        </p>
      ) : (
        <ul className="incident-attachment-list" data-testid="incident-attachment-list">
          {items.map((item, index) => {
            const attachmentId = item.id?.trim() ?? '';
            const fileName = item['file-name']?.trim() ?? '';
            const uploader = item['uploaded-by-email']?.trim() ?? '';
            const size = formatAttachmentSize(item['size-bytes'], i18n.language);
            const uploadedAt = formatIncidentDateTime(item['created-at'], i18n.language);
            const previewable = attachmentId !== '' && isSafeImageContentType(item['content-type']);
            const itemKey = attachmentId !== '' ? attachmentId : `attachment-${String(index)}`;
            return (
              <li
                key={itemKey}
                className="incident-attachment"
                data-testid={attachmentId !== '' ? `incident-attachment-${attachmentId}` : undefined}
              >
                {/* Anti-XSS (006 D2/AGENTS §3): el nombre es texto plano con su
                    etiqueta `dt` — un `<script>` en el file-name se pinta
                    literal, jamás se interpreta. El CSS destaca el nombre. */}
                <dl className="incident-attachment__facts">
                  <div className="incident-attachment__fact incident-attachment__fact--name">
                    <dt>{t('incident.attachment.name')}</dt>
                    <dd data-testid={`incident-attachment-${itemKey}-name`}>
                      {fileName !== '' ? fileName : t('incident.attachment.unknownName')}
                    </dd>
                  </div>
                  <div className="incident-attachment__fact">
                    <dt>{t('incident.attachment.type')}</dt>
                    <dd>{item['content-type'] ?? t('incident.attachment.unknownType')}</dd>
                  </div>
                  <div className="incident-attachment__fact">
                    <dt>{t('incident.attachment.size')}</dt>
                    <dd>{size ?? t('incident.attachment.unknownSize')}</dd>
                  </div>
                  <div className="incident-attachment__fact">
                    <dt>{t('incident.attachment.uploadedAt')}</dt>
                    <dd>{uploadedAt ?? t('incident.unknownDate')}</dd>
                  </div>
                  <div className="incident-attachment__fact">
                    <dt>{t('incident.attachment.uploadedBy')}</dt>
                    <dd>{uploader !== '' ? uploader : t('incident.attachment.unknownUploader')}</dd>
                  </div>
                </dl>

                {previewable && (
                  <AttachmentPreview
                    incidentId={incidentId}
                    attachmentId={attachmentId}
                    fileName={fileName !== '' ? fileName : t('incident.attachment.unknownName')}
                  />
                )}

                {attachmentId !== '' && (
                  <>
                    <button
                      type="button"
                      className="btn btn-secondary btn--sm"
                      aria-label={t('incident.attachment.download', { name: fileName })}
                      onClick={() => void onDownload(attachmentId, fileName)}
                    >
                      {t('incident.attachment.downloadButton')}
                    </button>
                    {failedDownloadIds.has(attachmentId) && (
                      <p className="incident-attachments__status" role="status">
                        {t('incident.attachment.downloadFailed')}
                      </p>
                    )}
                  </>
                )}
              </li>
            );
          })}
        </ul>
      )}

      {canUpload && (
        <div className="incident-attachments__upload">
          <button
            type="button"
            className="btn btn-secondary"
            data-testid="incident-attach-button"
            disabled={upload.isPending}
            aria-busy={upload.isPending}
            onClick={() => {
              setUploadErrorCode(null);
              fileInputRef.current?.click();
            }}
          >
            {upload.isPending ? t('incident.attachment.uploading') : t('incident.attachment.addButton')}
          </button>
          {/* Label accesible del input (aunque el control visible sea el botón
              — el input queda fuera del orden de tabulación deliberadamente:
              abrir el picker con teclado usa el botón). `.visually-hidden` es
              la primitiva del design system (styles.css §1). */}
          <label className="visually-hidden" htmlFor="incident-attachment-file">
            {t('incident.attachment.add')}
          </label>
          <input
            ref={fileInputRef}
            id="incident-attachment-file"
            type="file"
            className="visually-hidden"
            tabIndex={-1}
            disabled={upload.isPending}
            onChange={(event) => void onFileSelected(event)}
          />
          <p className="field__hint">{t('incident.attachment.hint')}</p>
        </div>
      )}
    </section>
  );
}
