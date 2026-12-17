import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { useAuthStore } from '../../auth/auth-store';
import {
  INCIDENTS_DEFAULT_PAGE_SIZE,
  type IncidentsListFilters,
} from '../api/incidents-api';
import { incidentErrorKey } from '../api/incidents-errors';
import { useIncidentsQuery } from '../hooks/use-incidents';
import { IncidentsTable } from '../components/IncidentsTable';
import { INCIDENTS_CREATE_PATH, incidentDetailPath } from '../lib/incident-routes';

/**
 * Techos del contrato (spec §5): pageSize 1..100, default 20. La UI ofrece los
 * mismos tramos que el directorio de usuarios (003) para no exponer el techo
 * como opción rara.
 */
const PAGE_SIZE_OPTIONS = [10, 20, 50, 100] as const;

/**
 * Página `/incidents` — lista paginada del board compartido (spec 006 US-2, D3).
 *
 * - Visible a TODA sesión autenticada: Reporter/Agent/Admin tienen `Incident:View`
 *   (catálogo 003) y el board es compartido (D3); no hay gate de UI por rol aquí
 *   (a diferencia de `/settings/taxonomy`). La autoridad es el backend por
 *   petición; un 403 ajeno se traduce al panel de permisos (UX, no control).
 * - Paginación server-side con React Query (`['incidents', sessionId, page,
 *   pageSize]`) + `keepPreviousData`; el total sale de `X-Total-Count` (no viaja
 *   en el cuerpo). Orden el entregado por el backend (DESC, T3b): sin re-orden.
 * - Fila → detalle (enlace en el título + clic de fila, patrón del design
 *   system de 003/005). Sin acciones de mutación en 006 (007 trae el ciclo).
 */
export function IncidentsListPage() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState<number>(INCIDENTS_DEFAULT_PAGE_SIZE);

  const filters: IncidentsListFilters = { page, pageSize };
  const incidentsQuery = useIncidentsQuery(filters, status === 'authenticated');

  const items = incidentsQuery.data?.items ?? [];
  const totalCount = incidentsQuery.data?.totalCount ?? 0;
  const pageCount = Math.max(1, Math.ceil(totalCount / pageSize));

  // Si la página actual quedó fuera del rango (p. ej. total bajó entre visitas),
  // se retrocede al último borde válido en lugar de dejar la tabla vacía.
  useEffect(() => {
    if (page > pageCount) {
      setPage(pageCount);
    }
  }, [page, pageCount]);

  const openIncident = useCallback(
    (id: string): void => {
      navigate(incidentDetailPath(id));
    },
    [navigate],
  );

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  const listError = incidentsQuery.isError ? toAuthApiError(incidentsQuery.error) : null;

  return (
    <section className="incidents-page" aria-labelledby="incidents-title">
      <header className="incidents-header">
        <div>
          <h2 id="incidents-title">{t('incident.list.title')}</h2>
          <p className="incidents-subtitle">{t('incident.list.subtitle')}</p>
        </div>
        <button
          type="button"
          className="btn btn-primary"
          onClick={() => {
            navigate(INCIDENTS_CREATE_PATH);
          }}
        >
          {t('incident.list.new')}
        </button>
      </header>

      {incidentsQuery.isPending && <p className="incidents-loading">{t('common.loading')}</p>}

      {listError !== null && (
        <div className="alert alert--danger" role="alert" data-testid="incidents-list-error">
          <p>{t(incidentErrorKey(listError.code))}</p>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => {
              void incidentsQuery.refetch();
            }}
          >
            {t('common.retry')}
          </button>
        </div>
      )}

      {incidentsQuery.data !== undefined && listError === null && (
        <>
          <IncidentsTable items={items} language={i18n.language} onOpen={openIncident} />

          <div className="incidents-pagination">
            <p className="incidents-pagination__summary">
              {t('incident.list.paginationSummary', { page, pageCount, total: totalCount })}
            </p>
            <button
              type="button"
              className="incidents-page-button"
              disabled={page <= 1}
              onClick={() => {
                setPage((current) => Math.max(1, current - 1));
              }}
            >
              {t('incident.list.previousPage')}
            </button>
            <button
              type="button"
              className="incidents-page-button"
              disabled={page >= pageCount}
              onClick={() => {
                setPage((current) => Math.min(pageCount, current + 1));
              }}
            >
              {t('incident.list.nextPage')}
            </button>
            <label htmlFor="incidents-page-size">{t('incident.list.pageSize')}</label>
            <select
              id="incidents-page-size"
              value={pageSize}
              onChange={(event) => {
                const next = Number.parseInt(event.target.value, 10);
                setPageSize(Number.isNaN(next) ? INCIDENTS_DEFAULT_PAGE_SIZE : next);
                setPage(1);
              }}
            >
              {PAGE_SIZE_OPTIONS.map((size) => (
                <option key={size} value={size}>
                  {size}
                </option>
              ))}
            </select>
          </div>
        </>
      )}
    </section>
  );
}
