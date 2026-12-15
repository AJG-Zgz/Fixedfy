import { forwardRef } from 'react';
import { useTranslation } from 'react-i18next';

/**
 * Retroalimentación de mutación (éxito/error con `Retry-After`) para las pantallas
 * de 2FA. Mismas clases del design system (`.alert--*`, `.alert__retry`) que los
 * formularios legacy; el `ref` permite mover el foco al aparecer (a11y, patrón de
 * `ChangePasswordForm`/`UsersPage`).
 */
export interface ActionFeedback {
  readonly kind: 'success' | 'error';
  readonly messageKey: string;
  readonly retrySeconds: number | null;
  /** true cuando el mensaje debe interpretarse como aviso informativo (p. ej. 409). */
  readonly info?: boolean;
}

interface FeedbackAlertProps {
  readonly feedback: ActionFeedback | null;
}

export const FeedbackAlert = forwardRef<HTMLDivElement, FeedbackAlertProps>(
  function FeedbackAlert({ feedback }, ref) {
    const { t } = useTranslation();
    if (feedback === null) {
      return null;
    }
    const variant =
      feedback.kind === 'success'
        ? 'alert alert--success'
        : feedback.info === true
          ? 'alert alert--info'
          : 'alert alert--danger';
    return (
      <div className={variant} role={feedback.kind === 'success' ? 'status' : 'alert'} tabIndex={-1} ref={ref}>
        <p>{t(feedback.messageKey)}</p>
        {feedback.retrySeconds !== null && (
          <p className="alert__retry">
            {t('twoFactor.retryInSeconds', { seconds: feedback.retrySeconds })}
          </p>
        )}
      </div>
    );
  },
);
