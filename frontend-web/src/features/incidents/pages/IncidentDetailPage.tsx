import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useLocation, useParams } from 'react-router-dom';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { useAuthStore } from '../../auth/auth-store';
import { IncidentStatusBadge } from '../components/IncidentStatusBadge';
import { useIncidentQuery } from '../hooks/use-incidents';
import { incidentErrorKey } from '../api/incidents-errors';
import {
  formatIncidentDateTime,
  isIncidentCreatedState,
} from '../lib/incident-form';
import { INCIDENTS_LIST_PATH } from '../lib/incident-routes';

/**
 * Página `/incidents/:id` — detalle read-only (spec 006 US-3, D7: acciones y
 * timeline llegan con 007; sin edición/borrado/transiciones).
 *
 * Seguridad (D2, anti-XSS): la descripción es Markdown ALMACENADO pero se
 * muestra como TEXTO PLANO SEGURO — JSX interpola la cadena escapada, cero
 * `dangerouslySetInnerHTML`, cero librerías de render; la clase
 * `.incident-description` preserva los saltos de línea con
 * `white-space: pre-wrap`. Un `<script>` en la descripción se pinta literal.
 *
 * 404 uniforme `IncidentNotFound` (inexistente o de otro tenant, sin oráculo):
 * mensaje `t()` + acción de volver. El aviso post-creación (state de nav) se
 * renderiza como región `role="status"` desechable — el «toast» mínimo sin
 * dependencias nuevas (plan §6).
 */
export function IncidentDetailPage() {
  const { t, i18n } = useTranslation();
  const location = useLocation();
  const params = useParams<{ id: string }>();
  const status = useAuthStore((state) => state.status);
  const id = params.id ?? '';
  const incidentQuery = useIncidentQuery(id, status === 'authenticated');
  const [createdDismissed, setCreatedDismissed] = useState(false);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  const header = (
    <>
      <h2 id="incident-detail-title">{t('incident.detail.heading')}</h2>
      <p className="incidents-subtitle">{t('incident.detail.subtitle')}</p>
    </>
  );

  const backLink = (
    <Link className="btn btn-secondary incident-back" to={INCIDENTS_LIST_PATH}>
      {t('incident.detail.back')}
    </Link>
  );

  const createdNotice =
    isIncidentCreatedState(location.state) && !createdDismissed ? (
      <div className="alert alert--success" role="status" data-testid="incident-created-toast">
        <p>{t('incident.created')}</p>
        <button
          type="button"
          className="btn btn-secondary btn--sm"
          onClick={() => {
            setCreatedDismissed(true);
          }}
        >
          {t('incident.createdDismiss')}
        </button>
      </div>
    ) : null;

  if (incidentQuery.isPending) {
    return (
      <section className="incidents-page incident-detail-page" aria-labelledby="incident-detail-title">
        {header}
        {createdNotice}
        <p className="incidents-loading">{t('common.loading')}</p>
      </section>
    );
  }

  if (incidentQuery.isError) {
    const error = toAuthApiError(incidentQuery.error);
    const notFound = error.code === 'IncidentNotFound';
    return (
      <section className="incidents-page incident-detail-page" aria-labelledby="incident-detail-title">
        {header}
        <div
          className={notFound ? 'alert alert--warning' : 'alert alert--danger'}
          role="alert"
          data-testid="incident-detail-error"
        >
          <p>{t(incidentErrorKey(error.code))}</p>
          {notFound ? (
            backLink
          ) : (
            <>
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => {
                  void incidentQuery.refetch();
                }}
              >
                {t('common.retry')}
              </button>
              {backLink}
            </>
          )}
        </div>
      </section>
    );
  }

  const incident = incidentQuery.data;
  const reporter = incident['created-by-email']?.trim() ?? '';
  const updated = incident['updated-at'];
  const language = i18n.language;

  return (
    <section
      className="incidents-page incident-detail-page"
      aria-labelledby="incident-detail-heading"
      data-testid="incident-detail"
    >
      <h2 id="incident-detail-heading" className="incident-detail-title">
        {incident.title ?? t('incident.unknownTitle')}
      </h2>
      {createdNotice}

      <dl className="incident-detail-facts" data-testid="incident-detail-facts">
        <div className="incident-detail-fact">
          <dt>{t('incident.list.columns.reference')}</dt>
          <dd className="incidents-ref" data-testid="incident-detail-reference">
            {incident.reference ?? t('incident.unknownReference')}
          </dd>
        </div>
        <div className="incident-detail-fact">
          <dt>{t('incident.list.columns.status')}</dt>
          <dd>
            <IncidentStatusBadge status={incident.status} />
          </dd>
        </div>
        <div className="incident-detail-fact">
          <dt>{t('incident.list.columns.category')}</dt>
          <dd>{incident['category-name'] ?? t('incident.unknownCategory')}</dd>
        </div>
        <div className="incident-detail-fact">
          <dt>{t('incident.list.columns.priority')}</dt>
          <dd>{incident['priority-name'] ?? t('incident.unknownPriority')}</dd>
        </div>
        <div className="incident-detail-fact">
          <dt>{t('incident.list.columns.reporter')}</dt>
          <dd>{reporter !== '' ? reporter : t('incident.unknownReporter')}</dd>
        </div>
        <div className="incident-detail-fact">
          <dt>{t('incident.list.columns.created')}</dt>
          <dd>{formatIncidentDateTime(incident['created-at'], language) ?? t('incident.unknownDate')}</dd>
        </div>
        <div className="incident-detail-fact">
          <dt>{t('incident.detail.updated')}</dt>
          <dd data-testid="incident-detail-updated">
            {updated === undefined || updated === null
              ? t('incident.detail.notUpdated')
              : (formatIncidentDateTime(updated, language) ?? t('incident.unknownDate'))}
          </dd>
        </div>
      </dl>

      <h3>{t('incident.detail.description')}</h3>
      {/* D2: texto plano seguro. Interpolación JSX (React escapa); NUNCA
          dangerouslySetInnerHTML ni parseo de Markdown en 006. */}
      <p className="incident-description" data-testid="incident-detail-description">
        {incident.description ?? ''}
      </p>

      {backLink}
    </section>
  );
}
