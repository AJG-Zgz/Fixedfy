import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { useAuthStore } from '../../auth/auth-store';
import { IncidentCreateForm } from '../components/IncidentCreateForm';
import { INCIDENTS_LIST_PATH } from '../lib/incident-routes';

/**
 * Página `/incidents/new` — alta de incidencia (spec 006 US-1). La página es el
 * marco (título, volver a la lista y gate de sesión); el formulario vive en
 * `IncidentCreateForm` (zod + selectores de taxonomía + errores por código).
 * Sin sesión → `/login`, como el resto del shell; la autoridad de
 * `Incident:Create` es el backend (403 → panel traducido en el formulario).
 */
export function CreateIncidentPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  return (
    <section className="incidents-page incident-create-page" aria-labelledby="incident-create-heading">
      <h2 id="incident-create-heading">{t('incident.form.heading')}</h2>
      <p className="incidents-subtitle">{t('incident.form.subtitle')}</p>

      <IncidentCreateForm />

      <button
        type="button"
        className="btn btn-secondary incident-back"
        onClick={() => {
          navigate(INCIDENTS_LIST_PATH);
        }}
      >
        {t('incident.form.back')}
      </button>
    </section>
  );
}
