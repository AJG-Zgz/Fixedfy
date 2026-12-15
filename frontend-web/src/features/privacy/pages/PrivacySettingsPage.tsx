import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { FeedbackAlert, type ActionFeedback } from '../../auth/two-factor/components/FeedbackAlert';
import { useAuthStore } from '../../auth/auth-store';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { privacyApi } from '../api/privacy-api';
import { privacyExportErrorKey } from '../api/privacy-errors';
import { DataExportCard } from '../components/DataExportCard';
import { DeleteAccountModal } from '../components/DeleteAccountModal';
import { downloadBlob } from '../lib/download';
import { ACCOUNT_DELETED_PATH } from './AccountDeletedPage';

/**
 * Página `/settings/privacy` (spec 004 US-7, WEB-02/T8): autoservicio RGPD.
 * Vive DENTRO de `PasswordChangeGate → TwoFactorGate → AppLayout` (decisión de
 * alcance WEB-02: aunque el backend exime `me/export` y `DELETE /me` solo del
 * gate 2FA, la entrada de gestión de cuenta queda tras los gates de UI; el
 * export pendiente de contraseña lo resolvería igualmente el backend con 403).
 *
 * No hay lectura de estado: la página no consulta el perfil (el export ES la
 * lectura); el borrado documenta la limitación MVP del campo de código opcional
 * (ver `DeleteAccountModal`).
 *
 * Tras el `204` de borrado: logout local con el patrón existente (`auth-store`
 * → evento `session-ended` → purga del caché de React Query, H-14/WB-01) y
 * navegación a `/account-deleted`, pantalla PÚBLICA fuera de los gates.
 */
export function PrivacySettingsPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);
  const logout = useAuthStore((state) => state.logout);

  const [exporting, setExporting] = useState(false);
  const [feedback, setFeedback] = useState<ActionFeedback | null>(null);
  const [deleteOpen, setDeleteOpen] = useState(false);
  const feedbackRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (feedback !== null) {
      feedbackRef.current?.focus();
    }
  }, [feedback]);

  const handleExport = useCallback(async (): Promise<void> => {
    setExporting(true);
    setFeedback(null);
    try {
      const result = await privacyApi.exportData();
      // La PII exportada va directa al disco del usuario: nunca a estado
      // persistente, query keys ni logs (solo el blob vive en memoria volátil).
      downloadBlob(result.blob, result.filename);
      setFeedback({ kind: 'success', messageKey: 'privacy.export.started', retrySeconds: null });
    } catch (cause) {
      const error = toAuthApiError(cause);
      setFeedback({
        kind: 'error',
        messageKey: privacyExportErrorKey(error.code),
        retrySeconds: error.retryAfterSeconds,
      });
    } finally {
      setExporting(false);
    }
  }, []);

  const handleDeleted = useCallback((): void => {
    setDeleteOpen(false);
    // 204: la cuenta y sus sesiones ya no existen en el backend; `logout()`
    // cierra SOLO el estado local (ignora el fallo remoto por diseño) y purga
    // la caché vía `session-ended`. La confirmación es pública: replace.
    void logout().finally(() => {
      navigate(ACCOUNT_DELETED_PATH, { replace: true });
    });
  }, [logout, navigate]);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  return (
    <section className="settings-privacy" aria-labelledby="settings-privacy-title">
      <h2 id="settings-privacy-title">{t('privacy.title')}</h2>
      <p className="users-subtitle">{t('privacy.subtitle')}</p>

      <FeedbackAlert ref={feedbackRef} feedback={feedback} />

      <DataExportCard
        exporting={exporting}
        onExport={() => {
          void handleExport();
        }}
      />

      <section className="card card--danger" aria-labelledby="privacy-delete-title">
        <header className="card__header">
          <h3 className="card__title" id="privacy-delete-title">
            {t('privacy.delete.title')}
          </h3>
        </header>
        <div className="card__body">
          <p>{t('privacy.delete.intro')}</p>
          <div className="alert alert--warning">
            <p>{t('privacy.delete.irreversible')}</p>
          </div>
        </div>
        <footer className="card__footer">
          <button
            type="button"
            className="btn btn-danger"
            onClick={() => {
              setDeleteOpen(true);
            }}
          >
            {t('privacy.delete.action')}
          </button>
        </footer>
      </section>

      {deleteOpen && (
        <DeleteAccountModal
          onClose={() => {
            setDeleteOpen(false);
          }}
          onDeleted={handleDeleted}
        />
      )}
    </section>
  );
}
