import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate } from 'react-router-dom';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { useAuthStore } from '../../auth/auth-store';
import { useManageUser, useUsersQuery } from '../hooks/use-users';
import { UsersTable } from '../components/UsersTable';
import { InviteForm } from '../components/InviteForm';
import type { ManageUserPatch, UserListItem, UsersListFilters } from '../api/users-api';
import { userErrorKey } from '../api/users-errors';

/** Techo del contrato (F-06): `pageSize` >100 se clampea en el server; la UI no lo ofrece. */
const PAGE_SIZE_OPTIONS = [10, 20, 50, 100] as const;
const DEFAULT_PAGE_SIZE = 20;

interface ActionFeedback {
  readonly kind: 'success' | 'error';
  readonly messageKey: string;
  readonly retrySeconds: number | null;
}

/**
 * Página `/users` (spec 003 US-5, tarea T7): tabla paginada con `X-Total-Count`,
 * invitación y acciones activar/desactivar/rol.
 *
 * Visibilidad del acceso: los claims del JWT (`sub`, `tenant_id`, `tenant_slug`)
 * NO exponen rol ni permisos — la autoridad es la membership resuelta en BD por
 * petición (D5). El frontend no puede observar `User:List`, así que la entrada
 * de navegación se muestra a la sesión autenticada y el backend deniega (`403`);
 * aquí ese caso se traduce a un panel «sin permiso» (decisión documentada para
 * T8/T9; ocultar por rol requeriría un endpoint `/me` inexistente en MVP).
 */
export function UsersPage() {
  const { t, i18n } = useTranslation();
  const status = useAuthStore((state) => state.status);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState<number>(DEFAULT_PAGE_SIZE);
  const [feedback, setFeedback] = useState<ActionFeedback | null>(null);
  const feedbackRef = useRef<HTMLDivElement>(null);

  const filters: UsersListFilters = { page, pageSize };
  const usersQuery = useUsersQuery(filters, status === 'authenticated');
  const manage = useManageUser();

  useEffect(() => {
    if (feedback !== null) {
      feedbackRef.current?.focus();
    }
  }, [feedback]);

  const handleManage = useCallback(
    async (user: UserListItem, patch: ManageUserPatch): Promise<boolean> => {
      try {
        await manage.mutateAsync({ userId: user.id, patch });
        setFeedback({
          kind: 'success',
          messageKey:
            patch.status === 'active'
              ? 'users.manageActivated'
              : patch.status === 'deactivated'
                ? 'users.manageDeactivated'
                : 'users.manageRoleChanged',
          retrySeconds: null,
        });
        return true;
      } catch (cause) {
        const error = toAuthApiError(cause);
        setFeedback({
          kind: 'error',
          messageKey: userErrorKey(error.code),
          retrySeconds: error.retryAfterSeconds,
        });
        return false;
      }
    },
    [manage],
  );

  const listError = usersQuery.isError ? toAuthApiError(usersQuery.error) : null;
  const items = usersQuery.data?.items ?? [];
  const totalCount = usersQuery.data?.totalCount ?? 0;
  const pageCount = Math.max(1, Math.ceil(totalCount / pageSize));

  // Si la página actual quedó fuera del rango (p. ej. tras desactivar/filtrar),
  // se retrocede al último borde válido en lugar de dejar la tabla vacía.
  useEffect(() => {
    if (page > pageCount) {
      setPage(pageCount);
    }
  }, [page, pageCount]);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  return (
    <section className="users-page" aria-labelledby="users-title">
      <h2 id="users-title">{t('users.title')}</h2>
      <p className="users-subtitle">{t('users.subtitle')}</p>

      {feedback !== null && (
        <div
          ref={feedbackRef}
          tabIndex={-1}
          className={feedback.kind === 'error' ? 'form-alert' : 'form-success'}
          role={feedback.kind === 'error' ? 'alert' : 'status'}
        >
          <p>{t(feedback.messageKey)}</p>
          {feedback.kind === 'error' && feedback.retrySeconds !== null && (
            <p className="form-alert__retry">
              {t('users.retryInSeconds', { seconds: feedback.retrySeconds })}
            </p>
          )}
        </div>
      )}

      {usersQuery.isPending && <p className="users-loading">{t('common.loading')}</p>}

      {listError !== null && (
        <div className="form-alert" role="alert">
          <p>
            {listError.code === 'Forbidden'
              ? t('users.accessDenied')
              : t(userErrorKey(listError.code))}
          </p>
          <button
            type="button"
            className="users-retry"
            onClick={() => {
              void usersQuery.refetch();
            }}
          >
            {t('common.retry')}
          </button>
        </div>
      )}

      {usersQuery.data !== undefined && listError === null && (
        <>
          <UsersTable
            users={items}
            busy={manage.isPending}
            language={i18n.language}
            onManage={handleManage}
          />

          <div className="users-pagination">
            <p className="users-pagination__summary">
              {t('users.paginationSummary', { page, pageCount, total: totalCount })}
            </p>
            <button
              type="button"
              className="users-page-button"
              disabled={page <= 1}
              onClick={() => {
                setPage((current) => Math.max(1, current - 1));
              }}
            >
              {t('users.previousPage')}
            </button>
            <button
              type="button"
              className="users-page-button"
              disabled={page >= pageCount}
              onClick={() => {
                setPage((current) => Math.min(pageCount, current + 1));
              }}
            >
              {t('users.nextPage')}
            </button>
            <label htmlFor="users-page-size">{t('users.pageSize')}</label>
            <select
              id="users-page-size"
              value={pageSize}
              onChange={(event) => {
                const next = Number.parseInt(event.target.value, 10);
                setPageSize(Number.isNaN(next) ? DEFAULT_PAGE_SIZE : next);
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

          <InviteForm />
        </>
      )}
    </section>
  );
}
