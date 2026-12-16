import { zodResolver } from '@hookform/resolvers/zod';
import { useRef } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ModalDialog } from '../../../components/ModalDialog';
import { toAuthApiError } from '../../auth/api/auth-errors';
import type { CategoryEntry } from '../api/taxonomy-api';
import { taxonomyErrorKey } from '../api/taxonomy-errors';
import { useUpdateCategory } from '../hooks/use-taxonomy';
import { editCategorySchema, type EditCategoryValues, type TaxonomyStatusValue } from '../lib/taxonomy-form';

const EDIT_FIELDS = ['name', 'description'] as const;

interface CategoryEditModalProps {
  readonly entry: CategoryEntry;
  readonly onClose: () => void;
  /** Tras el `200`: el padre muestra el feedback y la invalidación refresca la tabla. */
  readonly onSaved: () => void;
}

/**
 * Edición de categoría (spec 005 US-4, §6): formulario modal sobre `ModalDialog`
 * (trampón de foco, `Escape`, devolución del foco al disparador — primitiva de
 * 004). El PATCH es PARCIAL: solo viajan los campos MODIFICADOS. Contrato T4:
 * en PATCH `null` = ausente y `description: ""` = LIMPIAR, así que la
 * descripción vacía se envía como cadena vacía y NUNCA como null. Errores por
 * código: 409 `CategoryDuplicateName` (banner en el modal, que sigue abierto
 * para corregir el nombre), 404 uniforme cross-tenant, 400, 403, red.
 */
export function CategoryEditModal({ entry, onClose, onSaved }: CategoryEditModalProps) {
  const { t } = useTranslation();
  const update = useUpdateCategory();
  const alertRef = useRef<HTMLDivElement>(null);
  const currentDescription = entry.description ?? '';
  const {
    register,
    handleSubmit,
    watch,
    setFocus,
    formState: { errors },
  } = useForm<EditCategoryValues>({
    resolver: zodResolver(editCategorySchema),
    defaultValues: {
      name: entry.name,
      description: currentDescription,
      status: entry['is-active'] ? 'active' : 'inactive',
    },
  });

  const name = watch('name');
  const description = watch('description');
  const status = watch('status');
  const noChanges =
    name.trim() === entry.name &&
    description === currentDescription &&
    (status === 'active') === entry['is-active'];

  const onSubmit = async (values: EditCategoryValues): Promise<void> => {
    // Draft mutable local: `UpdateCategoryPatch` es readonly por contrato.
    const patch: { name?: string; description?: string; isActive?: boolean } = {};
    const trimmed = values.name.trim();
    if (trimmed !== entry.name) {
      patch.name = trimmed;
    }
    const detail = values.description.trim() === '' ? '' : values.description;
    if (detail !== currentDescription) {
      patch.description = detail;
    }
    if ((values.status === 'active') !== entry['is-active']) {
      patch.isActive = values.status === 'active';
    }
    try {
      await update.mutateAsync({ id: entry.id, patch });
      onSaved();
    } catch {
      // Error normalizado en `update.error`; el foco va al banner del modal.
      alertRef.current?.focus();
    }
  };

  const onInvalid = (formErrors: FieldErrors<EditCategoryValues>): void => {
    const firstInvalid = EDIT_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const nameError = errors.name?.message;
  const descriptionError = errors.description?.message;
  const serverError = update.isError ? toAuthApiError(update.error) : null;

  return (
    <ModalDialog titleId="taxonomy-edit-category-title" title={t('taxonomy.edit.categoryTitle')} onClose={onClose}>
      <form
        className="taxonomy-form"
        noValidate
        onSubmit={(event) => {
          void handleSubmit(onSubmit, onInvalid)(event);
        }}
      >
        {serverError !== null && (
          <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
            <p>{t(taxonomyErrorKey(serverError.code))}</p>
          </div>
        )}

        <div className="field">
          <label className="field__label" htmlFor="taxonomy-edit-category-name">
            {t('taxonomy.fields.name')}
          </label>
          <input
            id="taxonomy-edit-category-name"
            className="input"
            type="text"
            maxLength={100}
            autoComplete="off"
            aria-invalid={nameError !== undefined}
            aria-describedby={nameError !== undefined ? 'taxonomy-edit-category-name-error' : undefined}
            {...register('name')}
          />
          {nameError !== undefined && (
            <p id="taxonomy-edit-category-name-error" className="field__error">
              {t(nameError)}
            </p>
          )}
        </div>

        <div className="field">
          <label className="field__label" htmlFor="taxonomy-edit-category-description">
            {t('taxonomy.fields.description')}
          </label>
          <textarea
            id="taxonomy-edit-category-description"
            className="textarea"
            rows={2}
            maxLength={500}
            aria-invalid={descriptionError !== undefined}
            aria-describedby={
              descriptionError !== undefined
                ? 'taxonomy-edit-category-description-error'
                : 'taxonomy-edit-category-description-hint'
            }
            {...register('description')}
          />
          <p id="taxonomy-edit-category-description-hint" className="field__hint">
            {t('taxonomy.fields.descriptionHint')}
          </p>
          {descriptionError !== undefined && (
            <p id="taxonomy-edit-category-description-error" className="field__error">
              {t(descriptionError)}
            </p>
          )}
        </div>

        <fieldset className="field taxonomy-status-radios">
          <legend className="field__label">{t('taxonomy.fields.status')}</legend>
          {(
            [
              ['active', 'taxonomy.status.active'],
              ['inactive', 'taxonomy.status.inactive'],
            ] as ReadonlyArray<[TaxonomyStatusValue, string]>
          ).map(([value, labelKey]) => (
            <label key={value} className="taxonomy-radio" htmlFor={`taxonomy-edit-category-status-${value}`}>
              <input
                id={`taxonomy-edit-category-status-${value}`}
                type="radio"
                value={value}
                disabled={update.isPending}
                {...register('status')}
              />
              {t(labelKey)}
            </label>
          ))}
        </fieldset>

        <div className="modal__footer modal__footer--form">
          <button type="button" className="btn btn-secondary" onClick={onClose} disabled={update.isPending}>
            {t('taxonomy.cancel')}
          </button>
          <button
            type="submit"
            className="btn btn-primary"
            disabled={update.isPending || noChanges}
            aria-busy={update.isPending}
          >
            {update.isPending ? t('taxonomy.edit.saving') : t('taxonomy.edit.save')}
          </button>
        </div>
      </form>
    </ModalDialog>
  );
}
