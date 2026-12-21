import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { incidentErrorKey } from '../api/incidents-errors';
import { useAddIncidentComment } from '../hooks/use-incidents';
import { isRoleDenial } from '../lib/incident-capabilities';
import {
  addIncidentCommentSchema,
  INCIDENT_COMMENT_MAX_LENGTH,
  type AddIncidentCommentValues,
} from '../lib/incident-form';

/**
 * Formulario de comentario (spec 007 §6, US-3; react-hook-form + zod — AGENTS
 * §5). Reglas de forma espejo del VO `CommentBody` (1..5.000 tras trim; el
 * backend revalida con 400 `ValidationFailed`).
 *
 * - La casilla «Interno» se renderiza SOLO si `canCommentInternal` (perfil
 *   operador observable: Agent/Admin). Un Reporter que manipulase el DOM y la
 *   enviase recibe 403 `InternalCommentForbidden` (D9) — la casilla es UX, nunca
 *   control de autorización — y ese 403 degrada la vista de la sesión.
 * - En `Closed` la página no monta el formulario (D8 → 409 en el backend).
 * - El body viaja como texto plano al contrato; el render posterior lo pinta
 *   escapado (ver `IncidentCommentsSection`).
 */

interface IncidentCommentFormProps {
  readonly incidentId: string;
  readonly canCommentInternal: boolean;
  readonly onRoleDenied: () => void;
}

export function IncidentCommentForm({
  incidentId,
  canCommentInternal,
  onRoleDenied,
}: IncidentCommentFormProps) {
  const { t } = useTranslation();
  const addComment = useAddIncidentComment();
  const [errorCode, setErrorCode] = useState<string | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);

  const {
    register,
    handleSubmit,
    watch,
    reset,
    formState: { errors },
  } = useForm<AddIncidentCommentValues>({
    resolver: zodResolver(addIncidentCommentSchema),
    defaultValues: { body: '', isInternal: false },
  });

  useEffect(() => {
    if (errorCode !== null) {
      alertRef.current?.focus();
    }
  }, [errorCode]);

  const internalWatched = watch('isInternal');

  const onSubmit = async (values: AddIncidentCommentValues): Promise<void> => {
    setErrorCode(null);
    try {
      await addComment.mutateAsync({
        id: incidentId,
        body: values.body,
        // Un perfil sin permiso jamás manda interno (la casilla no existe); si
        // un DOM manipulado lo intentase, el 403 del backend es la autoridad.
        isInternal: canCommentInternal && values.isInternal,
      });
      reset({ body: '', isInternal: false });
    } catch (cause) {
      const error = toAuthApiError(cause);
      setErrorCode(error.code);
      if (isRoleDenial('comment', error)) {
        onRoleDenied();
      }
    }
  };

  const bodyError = errors.body?.message;

  return (
    <form
      className="incident-comment-form"
      noValidate
      aria-labelledby="incident-comment-form-title"
      data-testid="incident-comment-form"
      onSubmit={(event) => {
        void handleSubmit(onSubmit)(event);
      }}
    >
      <h4 id="incident-comment-form-title">{t('incident.comment.bodyLabel')}</h4>

      {errorCode !== null && (
        <div
          ref={alertRef}
          tabIndex={-1}
          className="alert alert--danger"
          role="alert"
          data-testid="incident-comment-error"
        >
          <p>{t(incidentErrorKey(errorCode))}</p>
        </div>
      )}

      <div className="field">
        <label className="field__label" htmlFor="incident-comment-body">
          {t('incident.comment.bodyLabel')}
        </label>
        <textarea
          id="incident-comment-body"
          className="textarea"
          rows={4}
          maxLength={INCIDENT_COMMENT_MAX_LENGTH}
          aria-invalid={bodyError !== undefined}
          aria-describedby={
            bodyError !== undefined
              ? 'incident-comment-body-error'
              : 'incident-comment-body-hint'
          }
          {...register('body')}
        />
        <p id="incident-comment-body-hint" className="field__hint">
          {t('incident.comment.bodyHint')}
        </p>
        {bodyError !== undefined && (
          <p id="incident-comment-body-error" className="field__error">
            {t(bodyError)}
          </p>
        )}
      </div>

      {canCommentInternal && (
        <div className="field field--inline">
          <label className="field__label" htmlFor="incident-comment-internal">
            <input
              id="incident-comment-internal"
              type="checkbox"
              aria-describedby="incident-comment-internal-hint"
              {...register('isInternal')}
            />{' '}
            {t('incident.comment.internalToggle')}
          </label>
          <p id="incident-comment-internal-hint" className="field__hint">
            {internalWatched
              ? t('incident.comment.internalOnHint')
              : t('incident.comment.internalOffHint')}
          </p>
        </div>
      )}

      <button
        type="submit"
        className="btn btn-primary"
        disabled={addComment.isPending}
        aria-busy={addComment.isPending}
      >
        {addComment.isPending ? t('incident.comment.submitting') : t('incident.comment.submit')}
      </button>
    </form>
  );
}
