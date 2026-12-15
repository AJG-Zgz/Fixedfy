import { useEffect, useRef, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

/**
 * Primitiva de modal según el contrato de markup de `styles.css` (D10/WEB-00):
 * overlay que cierra con click fuera y `Escape`, `role="dialog"` +
 * `aria-modal`/`aria-labelledby`, foco inicial en el diálogo y devolución del
 * foco al elemento previo al desmontar. La variante destructiva se pide con
 * `danger` + `confirmStep` (1 = introducción, 2 = confirmación firme), tal y
 * como los estiliza `.modal--danger[data-confirm-step]` — pensada para el
 * borrado de cuenta de WEB-02 (T8) además de desactivar 2FA/regenerar códigos.
 *
 * Accesibilidad: trampolín de foco simple dentro de `.modal__dialog` (Tab
 * circular); el botón de cierre lleva `aria-label` traducido (sin texto
 * user-facing embebido, AGENTS §5).
 */
interface ModalDialogProps {
  /** id del título (`aria-labelledby`). */
  readonly titleId: string;
  readonly title: string;
  readonly onClose: () => void;
  readonly children: ReactNode;
  readonly footer?: ReactNode;
  readonly danger?: boolean;
  readonly confirmStep?: 1 | 2;
}

const FOCUSABLE_SELECTOR =
  'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

export function ModalDialog({
  titleId,
  title,
  onClose,
  children,
  footer,
  danger = false,
  confirmStep,
}: ModalDialogProps) {
  const { t } = useTranslation();
  const dialogRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const opener = document.activeElement;
    dialogRef.current?.focus();
    const handleKeyDown = (event: globalThis.KeyboardEvent): void => {
      if (event.key === 'Escape') {
        onClose();
      }
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      if (opener instanceof HTMLElement) {
        opener.focus();
      }
    };
  }, [onClose]);

  const trapTab = (event: KeyboardEvent<HTMLDivElement>): void => {
    if (event.key !== 'Tab' || dialogRef.current === null) {
      return;
    }
    const focusable = [...dialogRef.current.querySelectorAll<HTMLElement>(FOCUSABLE_SELECTOR)];
    if (focusable.length === 0) {
      return;
    }
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    const active = document.activeElement;
    if (event.shiftKey && (active === first || active === dialogRef.current)) {
      event.preventDefault();
      last?.focus();
    } else if (!event.shiftKey && active === last) {
      event.preventDefault();
      first?.focus();
    }
  };

  const onOverlayClick = (event: MouseEvent<HTMLDivElement>): void => {
    // Solo click en el overlay (no burbuja desde el diálogo): cierra.
    if (event.target === event.currentTarget) {
      onClose();
    }
  };

  const wrapperClass = danger ? 'modal modal--danger' : 'modal';

  return (
    <div className={wrapperClass} role="presentation" onClick={onOverlayClick}>
      <div
        className="modal__dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        ref={dialogRef}
        onKeyDown={trapTab}
        {...(confirmStep === undefined ? {} : { 'data-confirm-step': confirmStep })}
      >
        <header className="modal__header">
          <h2 className="modal__title" id={titleId}>
            {title}
          </h2>
          <button
            type="button"
            className="modal__close"
            aria-label={t('twoFactor.modal.close')}
            onClick={onClose}
          >
            ×
          </button>
        </header>
        <div className="modal__body">{children}</div>
        {footer !== undefined && <footer className="modal__footer">{footer}</footer>}
      </div>
    </div>
  );
}
