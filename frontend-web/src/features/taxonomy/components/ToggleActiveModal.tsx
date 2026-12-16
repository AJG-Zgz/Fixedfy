import { useTranslation } from 'react-i18next';
import { ModalDialog } from '../../../components/ModalDialog';

interface ToggleActiveModalProps {
  /** Nombre de la entrada (dato del tenant, se interpola en el título). */
  readonly entryName: string;
  /** `false` = desactivar (peligro); `true` = reactivar. */
  readonly nextActive: boolean;
  readonly busy: boolean;
  readonly onClose: () => void;
  readonly onConfirm: () => void;
}

/**
 * Confirmación accesible de desactivar/reactivar (spec 005 §6): primitiva
 * `ModalDialog` de 004 (role=dialog + aria-modal/labelledby, foco inicial en el
 * diálogo, trampón de Tab, `Escape`/click-fuera y devolución del foco al
 * disparador). Desactivar usa la variante destructiva (`.modal--danger`, botón
 * `.btn-danger.modal__confirm`) SIN step 2: no borra datos (D2 — sin borrado
 * físico), así que un solo paso de confirmación es proporcional; reactivar es
 * informativa. El texto explica siempre las consecuencias (invisible en 006,
 * visible aquí, historial intacto).
 */
export function ToggleActiveModal({
  entryName,
  nextActive,
  busy,
  onClose,
  onConfirm,
}: ToggleActiveModalProps) {
  const { t } = useTranslation();

  return (
    <ModalDialog
      titleId="taxonomy-toggle-active-title"
      title={t(nextActive ? 'taxonomy.reactivate.title' : 'taxonomy.deactivate.title', { name: entryName })}
      onClose={onClose}
      danger={!nextActive}
      confirmStep={nextActive ? undefined : 1}
      footer={
        <>
          <button type="button" className="btn btn-secondary" onClick={onClose} disabled={busy}>
            {t('taxonomy.cancel')}
          </button>
          <button
            type="button"
            className={nextActive ? 'btn btn-primary' : 'btn btn-danger modal__confirm'}
            disabled={busy}
            aria-busy={busy}
            onClick={onConfirm}
          >
            {busy
              ? t(nextActive ? 'taxonomy.reactivate.working' : 'taxonomy.deactivate.working')
              : t(nextActive ? 'taxonomy.reactivate.confirm' : 'taxonomy.deactivate.confirm')}
          </button>
        </>
      }
    >
      <div className="modal__body-text">
        <p>{t(nextActive ? 'taxonomy.reactivate.info' : 'taxonomy.deactivate.warning', { name: entryName })}</p>
      </div>
    </ModalDialog>
  );
}
