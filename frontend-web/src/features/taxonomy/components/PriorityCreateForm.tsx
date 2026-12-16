import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { AuthApiError, toAuthApiError } from '../../auth/api/auth-errors';
import { useCreatePriority } from '../hooks/use-taxonomy';
import { createPrioritySchema, type CreatePriorityValues } from '../lib/taxonomy-form';
import { taxonomyErrorKey } from '../api/taxonomy-errors';

/** Campos en orden de foco para `onInvalid` (patrón `InviteForm`). */
const PRIORITY_FIELDS = ['name', 'sortOrder'] as const;

/**
 * Formulario de creación de prioridad (spec 005 US-3, §6): nombre 1..100 y
 * `sort-order` entero 1..100 (VO `SortOrder`; la regla 4 del dominio). Errores
 * del server por código (`taxonomyErrorKey`): 409 `PriorityDuplicateName`,
 * 422 `TaxonomyLimitExceeded`, 400/403/red. El orden de la tabla lo decide el
 * backend; aquí solo se fija el valor del campo (sin drag&drop, fuera de spec).
 */
export function PriorityCreateForm() {
  const { t } = useTranslation();
  const create = useCreatePriority();
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const [justCreated, setJustCreated] = useState<string | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    reset,
    setFocus,
    formState: { errors },
  } = useForm<CreatePriorityValues>({
    resolver: zodResolver(createPrioritySchema),
    defaultValues: { name: '', sortOrder: undefined },
  });

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  const onSubmit = async (values: CreatePriorityValues): Promise<void> => {
    setServerError(null);
    setJustCreated(null);
    try {
      const created = await create.mutateAsync({
        name: values.name,
        sortOrder: values.sortOrder,
      });
      setJustCreated(created.name);
      reset({ name: '', sortOrder: undefined });
    } catch (cause) {
      setServerError(toAuthApiError(cause));
    }
  };

  const onInvalid = (formErrors: FieldErrors<CreatePriorityValues>): void => {
    const firstInvalid = PRIORITY_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const nameError = errors.name?.message;
  const sortOrderError = errors.sortOrder?.message;

  return (
    <form
      className="taxonomy-form"
      noValidate
      aria-labelledby="taxonomy-create-priority-title"
      onSubmit={(event) => {
        void handleSubmit(onSubmit, onInvalid)(event);
      }}
    >
      <h3 id="taxonomy-create-priority-title">{t('taxonomy.createPriority.title')}</h3>

      {serverError !== null && (
        <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(taxonomyErrorKey(serverError.code))}</p>
        </div>
      )}

      {justCreated !== null && (
        <div className="alert alert--success" role="status">
          <p>{t('taxonomy.createPriority.success')}</p>
        </div>
      )}

      <div className="field">
        <label className="field__label" htmlFor="taxonomy-create-priority-name">
          {t('taxonomy.fields.name')}
        </label>
        <input
          id="taxonomy-create-priority-name"
          className="input"
          type="text"
          maxLength={100}
          autoComplete="off"
          aria-invalid={nameError !== undefined}
          aria-describedby={
            nameError !== undefined ? 'taxonomy-create-priority-name-error' : undefined
          }
          {...register('name')}
        />
        {nameError !== undefined && (
          <p id="taxonomy-create-priority-name-error" className="field__error">
            {t(nameError)}
          </p>
        )}
      </div>

      <div className="field">
        <label className="field__label" htmlFor="taxonomy-create-priority-sort-order">
          {t('taxonomy.fields.sortOrder')}
        </label>
        <input
          id="taxonomy-create-priority-sort-order"
          className="input"
          type="number"
          inputMode="numeric"
          min={1}
          max={100}
          step={1}
          aria-invalid={sortOrderError !== undefined}
          aria-describedby={
            sortOrderError !== undefined
              ? 'taxonomy-create-priority-sort-order-error'
              : 'taxonomy-create-priority-sort-order-hint'
          }
          {...register('sortOrder', { valueAsNumber: true })}
        />
        <p id="taxonomy-create-priority-sort-order-hint" className="field__hint">
          {t('taxonomy.fields.sortOrderHint')}
        </p>
        {sortOrderError !== undefined && (
          <p id="taxonomy-create-priority-sort-order-error" className="field__error">
            {t(sortOrderError)}
          </p>
        )}
      </div>

      <button
        type="submit"
        className="btn btn-primary"
        disabled={create.isPending}
        aria-busy={create.isPending}
      >
        {create.isPending ? t('taxonomy.createPriority.submitting') : t('taxonomy.createPriority.submit')}
      </button>
    </form>
  );
}
