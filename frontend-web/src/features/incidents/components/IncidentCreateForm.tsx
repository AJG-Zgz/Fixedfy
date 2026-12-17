import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState, type ChangeEvent } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import { AuthApiError, toAuthApiError } from '../../auth/api/auth-errors';
import { useCategoriesQuery, usePrioritiesQuery } from '../../taxonomy/hooks/use-taxonomy';
import { taxonomyErrorKey } from '../../taxonomy/api/taxonomy-errors';
import { incidentErrorKey } from '../api/incidents-errors';
import { useCreateIncident } from '../hooks/use-incidents';
import {
  createIncidentSchema,
  INCIDENT_CREATED_STATE_KEY,
  INCIDENT_DESCRIPTION_MAX_LENGTH,
  INCIDENT_FORM_FIELDS,
  INCIDENT_TITLE_MAX_LENGTH,
  incidentFormFieldForServerError,
  type CreateIncidentValues,
} from '../lib/incident-form';
import { incidentDetailPath } from '../lib/incident-routes';

/**
 * Formulario de creación de incidencias (spec 006 US-1, §6): `react-hook-form +
 * zod` (título 1..150, descripción 1..10.000 — la longitud viaja cruda, el VO
 * no trima) y selectores de categoría/prioridad alimentados por los hooks de la
 * feature 005 (`useCategoriesQuery`/`usePrioritiesQuery`, keys `['categories'|
 * 'priorities', sessionId]` compartidas: SIN fetch duplicado) mostrando SOLO
 * entradas `is-active: true` (D6 — las inactivas no se ofrecen; el backend aún
 * las rechazaría con 422 si cambian entre la carga y el envío).
 *
 * Éxito (201): invalidación de `['incidents', …]` (hook) + navegación al
 * DETALLE con estado `incidentCreated` (el aviso de éxito vive allí, patrón
 * «toast» mínimo del design system: región `role="status"` desechable, sin
 * librería nueva — plan §6). Si el 201 no resolviera id (contrato defensivo),
 * el aviso se queda en el formulario y no se navega.
 *
 * Errores mapeados a `t()` por código ProblemDetails:
 * - 422 `InvalidCategory`/`InvalidPriority` → mensaje EN EL CAMPO del selector.
 * - 403 `QuotaExceeded` → banner de cuota destacado (warning).
 * - 400 `ValidationFailed`/`BadRequest` → banner genérico + mensajes por campo
 *   desde `ProblemDetails.errors` (texto ya localizado por el backend; si no
 *   coincide con ningún campo, solo el banner).
 * - 403 `Forbidden`/`NoActiveMembership`, red y desconocidos → banner traducido.
 */

interface ServerFeedback {
  readonly code: string;
}

export function IncidentCreateForm() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const create = useCreateIncident();
  const categoriesQuery = useCategoriesQuery();
  const prioritiesQuery = usePrioritiesQuery();
  const [serverError, setServerError] = useState<ServerFeedback | null>(null);
  const [createdFallback, setCreatedFallback] = useState(false);
  const alertRef = useRef<HTMLDivElement>(null);

  const {
    register,
    handleSubmit,
    reset,
    setError,
    clearErrors,
    setFocus,
    formState: { errors },
  } = useForm<CreateIncidentValues>({
    resolver: zodResolver(createIncidentSchema),
    defaultValues: { title: '', description: '', categoryId: '', priorityId: '' },
  });

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  // Solo el dominio activo (D6); el orden de entrega del backend se respeta.
  const activeCategories = (categoriesQuery.data ?? []).filter((entry) => entry['is-active']);
  const activePriorities = (prioritiesQuery.data ?? []).filter((entry) => entry['is-active']);
  const taxonomyLoading = categoriesQuery.isPending || prioritiesQuery.isPending;
  const taxonomyError = categoriesQuery.isError
    ? toAuthApiError(categoriesQuery.error)
    : prioritiesQuery.isError
      ? toAuthApiError(prioritiesQuery.error)
      : null;

  const applyServerFailure = (error: AuthApiError): void => {
    if (error.code === 'InvalidCategory') {
      setError('categoryId', { type: 'server', message: 'incident.errors.InvalidCategory' });
      return;
    }
    if (error.code === 'InvalidPriority') {
      setError('priorityId', { type: 'server', message: 'incident.errors.InvalidPriority' });
      return;
    }
    if (error.code === 'ValidationFailed' || error.code === 'BadRequest') {
      for (const [serverField, messages] of Object.entries(error.fieldErrors)) {
        const field = incidentFormFieldForServerError(serverField);
        const message = messages[0];
        if (field !== undefined && message !== undefined) {
          // `message` viene localizado del backend (IncidentTexts ES/EN); si no
          // fuera clave i18n, `t()` lo devuelve literal (fallback i18next).
          setError(field, { type: 'server', message });
        }
      }
      setServerError({ code: error.code });
      return;
    }
    setServerError({ code: error.code });
  };

  const onSubmit = async (values: CreateIncidentValues): Promise<void> => {
    setServerError(null);
    setCreatedFallback(false);
    try {
      const result = await create.mutateAsync({
        title: values.title,
        description: values.description,
        categoryId: values.categoryId,
        priorityId: values.priorityId,
      });
      reset({ title: '', description: '', categoryId: '', priorityId: '' });
      if (result.incidentId !== '') {
        // Decisión de UX (T5, a ratificar): ir al DETALLE — la referencia
        // INC-NNNNNN recién creada es el resultado que el reporter busca; la
        // lista queda a un «Volver» y ya está invalidada por el hook.
        navigate(incidentDetailPath(result.incidentId), {
          state: { [INCIDENT_CREATED_STATE_KEY]: true },
        });
        return;
      }
      setCreatedFallback(true);
    } catch (cause) {
      applyServerFailure(toAuthApiError(cause));
    }
  };

  const onInvalid = (formErrors: FieldErrors<CreateIncidentValues>): void => {
    const firstInvalid = INCIDENT_FORM_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const titleError = errors.title?.message;
  const descriptionError = errors.description?.message;
  const categoryError = errors.categoryId?.message;
  const priorityError = errors.priorityId?.message;

  return (
    <form
      className="incident-form"
      noValidate
      aria-labelledby="incident-create-form-title"
      onSubmit={(event) => {
        void handleSubmit(onSubmit, onInvalid)(event);
      }}
    >
      <h3 id="incident-create-form-title">{t('incident.form.title')}</h3>

      {serverError !== null && (
        <div
          ref={alertRef}
          tabIndex={-1}
          className={
            serverError.code === 'QuotaExceeded' ? 'alert alert--warning' : 'alert alert--danger'
          }
          role="alert"
          data-testid="incident-form-alert"
        >
          <p>{t(incidentErrorKey(serverError.code))}</p>
        </div>
      )}

      {createdFallback && (
        <div className="alert alert--success" role="status" data-testid="incident-form-success">
          <p>{t('incident.created')}</p>
        </div>
      )}

      <div className="field">
        <label className="field__label" htmlFor="incident-create-title">
          {t('incident.form.fieldTitle')}
        </label>
        <input
          id="incident-create-title"
          className="input"
          type="text"
          maxLength={INCIDENT_TITLE_MAX_LENGTH}
          autoComplete="off"
          aria-invalid={titleError !== undefined}
          aria-describedby={titleError !== undefined ? 'incident-create-title-error' : undefined}
          {...register('title')}
        />
        {titleError !== undefined && (
          <p id="incident-create-title-error" className="field__error">
            {t(titleError)}
          </p>
        )}
      </div>

      <div className="field">
        <label className="field__label" htmlFor="incident-create-description">
          {t('incident.form.fieldDescription')}
        </label>
        <textarea
          id="incident-create-description"
          className="textarea"
          rows={6}
          maxLength={INCIDENT_DESCRIPTION_MAX_LENGTH}
          aria-invalid={descriptionError !== undefined}
          aria-describedby={
            descriptionError !== undefined
              ? 'incident-create-description-error'
              : 'incident-create-description-hint'
          }
          {...register('description')}
        />
        <p id="incident-create-description-hint" className="field__hint">
          {t('incident.form.fieldDescriptionHint')}
        </p>
        {descriptionError !== undefined && (
          <p id="incident-create-description-error" className="field__error">
            {t(descriptionError)}
          </p>
        )}
      </div>

      {taxonomyLoading && <p className="incidents-loading">{t('common.loading')}</p>}
      {taxonomyError !== null && (
        <div className="alert alert--danger" role="alert">
          <p>{t(taxonomyErrorKey(taxonomyError.code))}</p>
        </div>
      )}

      <div className="field">
        <label className="field__label" htmlFor="incident-create-category">
          {t('incident.form.fieldCategory')}
        </label>
        <select
          id="incident-create-category"
          className="select"
          disabled={taxonomyLoading || taxonomyError !== null}
          aria-invalid={categoryError !== undefined}
          aria-describedby={
            categoryError !== undefined ? 'incident-create-category-error' : undefined
          }
          {...register('categoryId', {
            // El evento lo tipa RHF como `any` (validator.d.ts); se acota aquí.
            onChange: (event: ChangeEvent<HTMLSelectElement>) => {
              if (event.target.value !== '') {
                clearErrors('categoryId');
              }
            },
          })}
        >
          <option value="">{t('incident.form.categoryPlaceholder')}</option>
          {activeCategories.map((entry) => (
            <option key={entry.id} value={entry.id}>
              {entry.name}
            </option>
          ))}
        </select>
        {!taxonomyLoading && !taxonomyError && activeCategories.length === 0 && (
          <p className="field__hint">{t('incident.form.noCategories')}</p>
        )}
        {categoryError !== undefined && (
          <p id="incident-create-category-error" className="field__error">
            {t(categoryError)}
          </p>
        )}
      </div>

      <div className="field">
        <label className="field__label" htmlFor="incident-create-priority">
          {t('incident.form.fieldPriority')}
        </label>
        <select
          id="incident-create-priority"
          className="select"
          disabled={taxonomyLoading || taxonomyError !== null}
          aria-invalid={priorityError !== undefined}
          aria-describedby={
            priorityError !== undefined ? 'incident-create-priority-error' : undefined
          }
          {...register('priorityId', {
            onChange: (event: ChangeEvent<HTMLSelectElement>) => {
              if (event.target.value !== '') {
                clearErrors('priorityId');
              }
            },
          })}
        >
          <option value="">{t('incident.form.priorityPlaceholder')}</option>
          {activePriorities.map((entry) => (
            <option key={entry.id} value={entry.id}>
              {entry.name}
            </option>
          ))}
        </select>
        {!taxonomyLoading && !taxonomyError && activePriorities.length === 0 && (
          <p className="field__hint">{t('incident.form.noPriorities')}</p>
        )}
        {priorityError !== undefined && (
          <p id="incident-create-priority-error" className="field__error">
            {t(priorityError)}
          </p>
        )}
      </div>

      <button
        type="submit"
        className="btn btn-primary"
        disabled={create.isPending || taxonomyLoading}
        aria-busy={create.isPending}
      >
        {create.isPending ? t('incident.form.submitting') : t('incident.form.submit')}
      </button>
    </form>
  );
}
