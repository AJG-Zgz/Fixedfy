import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { AuthApiError, toAuthApiError } from '../../auth/api/auth-errors';
import { useCreateCategory } from '../hooks/use-taxonomy';
import { createCategorySchema, type CreateCategoryValues } from '../lib/taxonomy-form';
import { taxonomyErrorKey } from '../api/taxonomy-errors';

/** Campos en orden de foco para `onInvalid` (patrón `InviteForm`, spec 003). */
const CATEGORY_FIELDS = ['name', 'description'] as const;

/**
 * Formulario de creación de categoría (spec 005 US-3, §6): `react-hook-form +
 * zod` (nombre 1..100, descripción opcional ≤500; la unicidad/longitud la
 * revalida el backend). Errores del server traducidos por código ProblemDetails
 * (`taxonomyErrorKey`): 409 `CategoryDuplicateName`, 422 `TaxonomyLimitExceeded`,
 * 400 `ValidationFailed`, 403 `Forbidden` y red. El éxito muestra un `status`,
 * resetea el formulario y la invalidación de `['categories', sessionId]`
 * refresca la tabla.
 */
export function CategoryCreateForm() {
  const { t } = useTranslation();
  const create = useCreateCategory();
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const [justCreated, setJustCreated] = useState<string | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    reset,
    setFocus,
    formState: { errors },
  } = useForm<CreateCategoryValues>({
    resolver: zodResolver(createCategorySchema),
    defaultValues: { name: '', description: '' },
  });

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  const onSubmit = async (values: CreateCategoryValues): Promise<void> => {
    setServerError(null);
    setJustCreated(null);
    try {
      const created = await create.mutateAsync({
        name: values.name,
        description: values.description === '' ? null : values.description,
      });
      setJustCreated(created.name);
      reset({ name: '', description: '' });
    } catch (cause) {
      setServerError(toAuthApiError(cause));
    }
  };

  const onInvalid = (formErrors: FieldErrors<CreateCategoryValues>): void => {
    const firstInvalid = CATEGORY_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const nameError = errors.name?.message;
  const descriptionError = errors.description?.message;

  return (
    <form
      className="taxonomy-form"
      noValidate
      aria-labelledby="taxonomy-create-category-title"
      onSubmit={(event) => {
        void handleSubmit(onSubmit, onInvalid)(event);
      }}
    >
      <h3 id="taxonomy-create-category-title">{t('taxonomy.createCategory.title')}</h3>

      {serverError !== null && (
        <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(taxonomyErrorKey(serverError.code))}</p>
        </div>
      )}

      {justCreated !== null && (
        <div className="alert alert--success" role="status">
          <p>{t('taxonomy.createCategory.success')}</p>
        </div>
      )}

      <div className="field">
        <label className="field__label" htmlFor="taxonomy-create-category-name">
          {t('taxonomy.fields.name')}
        </label>
        <input
          id="taxonomy-create-category-name"
          className="input"
          type="text"
          maxLength={100}
          autoComplete="off"
          aria-invalid={nameError !== undefined}
          aria-describedby={
            nameError !== undefined ? 'taxonomy-create-category-name-error' : undefined
          }
          {...register('name')}
        />
        {nameError !== undefined && (
          <p id="taxonomy-create-category-name-error" className="field__error">
            {t(nameError)}
          </p>
        )}
      </div>

      <div className="field">
        <label className="field__label" htmlFor="taxonomy-create-category-description">
          {t('taxonomy.fields.description')}
        </label>
        <textarea
          id="taxonomy-create-category-description"
          className="textarea"
          rows={2}
          maxLength={500}
          aria-invalid={descriptionError !== undefined}
          aria-describedby={
            descriptionError !== undefined
              ? 'taxonomy-create-category-description-error'
              : 'taxonomy-create-category-description-hint'
          }
          {...register('description')}
        />
        <p id="taxonomy-create-category-description-hint" className="field__hint">
          {t('taxonomy.fields.descriptionHint')}
        </p>
        {descriptionError !== undefined && (
          <p id="taxonomy-create-category-description-error" className="field__error">
            {t(descriptionError)}
          </p>
        )}
      </div>

      <button
        type="submit"
        className="btn btn-primary"
        disabled={create.isPending}
        aria-busy={create.isPending}
      >
        {create.isPending ? t('taxonomy.createCategory.submitting') : t('taxonomy.createCategory.submit')}
      </button>
    </form>
  );
}
