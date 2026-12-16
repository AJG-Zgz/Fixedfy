import { zodResolver } from '@hookform/resolvers/zod';
import { useRef } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ModalDialog } from '../../../components/ModalDialog';
import { toAuthApiError } from '../../auth/api/auth-errors';
import type { PriorityEntry } from '../api/taxonomy-api';
import { taxonomyErrorKey } from '../api/taxonomy-errors';
import { useUpdatePriority } from '../hooks/use-taxonomy';
import { editPrioritySchema, type EditPriorityValues, type TaxonomyStatusValue } from '../lib/taxonomy-form';

const EDIT_FIELDS = ['name', 'sortOrder'] as const;

interface PriorityEditModalProps {
  readonly entry: PriorityEntry;
  readonly onClose: () => void;
  /** Tras el `200`: el padre muestra el feedback y la invalidación refresca la tabla. */
  readonly onSaved: () => void;
}

/**
 * Edición de prioridad (spec 005 US-4, §6): nombre (1..100), `sort-order`
 * (entero 1..100, VO `SortOrder` — reordenación por campo, no drag&drop) y
 * estado. PATCH parcial: solo los campos modificados; el reordenamiento de la
 * lista lo decide el backend al reconsultar. Errores por código: 409
 * `PriorityDuplicateName`, 404 uniforme, 400, 403, red.
 */
export function PriorityEditModal({ entry, onClose, onSaved }: PriorityEditModalProps) {
  const { t } = useTranslation();
  const update = useUpdatePriority();
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    watch,
    setFocus,
    formState: { errors },
  } = useForm<EditPriorityValues>({
    resolver: zodResolver(editPrioritySchema),
    defaultValues: {
      name: entry.name,
      sortOrder: entry['sort-order'],
      status: entry['is-active'] ? 'active' : 'inactive',
    },
  });

  const name = watch('name');
  const sortOrder = watch('sortOrder');
  const status = watch('status');
  const noChanges =
    name.trim() === entry.name && sortOrder === entry['sort-order'] && (status === 'active') === entry['is-active'];

  const onSubmit = async (values: EditPriorityValues): Promise<void> => {
    // Draft mutable local: `UpdatePriorityPatch` es readonly por contrato.
    const patch: { name?: string; sortOrder?: number; isActive?: boolean } = {};
    const trimmed = values.name.trim();
    if (trimmed !== entry.name) {
      patch.name = trimmed;
    }
    if (values.sortOrder !== entry['sort-order']) {
      patch.sortOrder = values.sortOrder;
    }
    if ((values.status === 'active') !== entry['is-active']) {
      patch.isActive = values.status === 'active';
    }
    try {
      await update.mutateAsync({ id: entry.id, patch });
      onSaved();
    } catch {
      alertRef.current?.focus();
    }
  };

  const onInvalid = (formErrors: FieldErrors<EditPriorityValues>): void => {
    const firstInvalid = EDIT_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const nameError = errors.name?.message;
  const sortOrderError = errors.sortOrder?.message;
  const serverError = update.isError ? toAuthApiError(update.error) : null;

  return (
    <ModalDialog titleId="taxonomy-edit-priority-title" title={t('taxonomy.edit.priorityTitle')} onClose={onClose}>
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
          <label className="field__label" htmlFor="taxonomy-edit-priority-name">
            {t('taxonomy.fields.name')}
          </label>
          <input
            id="taxonomy-edit-priority-name"
            className="input"
            type="text"
            maxLength={100}
            autoComplete="off"
            aria-invalid={nameError !== undefined}
            aria-describedby={nameError !== undefined ? 'taxonomy-edit-priority-name-error' : undefined}
            {...register('name')}
          />
          {nameError !== undefined && (
            <p id="taxonomy-edit-priority-name-error" className="field__error">
              {t(nameError)}
            </p>
          )}
        </div>

        <div className="field">
          <label className="field__label" htmlFor="taxonomy-edit-priority-sort-order">
            {t('taxonomy.fields.sortOrder')}
          </label>
          <input
            id="taxonomy-edit-priority-sort-order"
            className="input"
            type="number"
            inputMode="numeric"
            min={1}
            max={100}
            step={1}
            aria-invalid={sortOrderError !== undefined}
            aria-describedby={
              sortOrderError !== undefined
                ? 'taxonomy-edit-priority-sort-order-error'
                : 'taxonomy-edit-priority-sort-order-hint'
            }
            {...register('sortOrder', { valueAsNumber: true })}
          />
          <p id="taxonomy-edit-priority-sort-order-hint" className="field__hint">
            {t('taxonomy.fields.sortOrderHint')}
          </p>
          {sortOrderError !== undefined && (
            <p id="taxonomy-edit-priority-sort-order-error" className="field__error">
              {t(sortOrderError)}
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
            <label key={value} className="taxonomy-radio" htmlFor={`taxonomy-edit-priority-status-${value}`}>
              <input
                id={`taxonomy-edit-priority-status-${value}`}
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
