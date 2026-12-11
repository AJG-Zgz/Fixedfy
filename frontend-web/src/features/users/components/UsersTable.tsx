import { useTranslation } from 'react-i18next';
import type { ManageUserPatch, UserListItem } from '../api/users-api';
import { UserRowActions } from './UserRowActions';
import { formatContractDate, roleLabelKey, statusLabelKey } from './user-labels';

interface UsersTableProps {
  readonly users: readonly UserListItem[];
  /** Verdadero mientras una mutación está en curso (congela acciones). */
  readonly busy: boolean;
  /** Idioma activo para el formato de fechas (i18next). */
  readonly language: string;
  readonly onManage: (user: UserListItem, patch: ManageUserPatch) => Promise<boolean>;
}

/**
 * Tabla del directorio (spec 003 US-5). El email es PII: SOLO lo ve el Admin de
 * la propia organización porque el backend ya filtró por tenant y exigió
 * `User:List`; la tabla nunca consulta datos de otra org (404/no-listado, US-7).
 * La paginación y el `X-Total-Count` los gestiona la página.
 */
export function UsersTable({ users, busy, language, onManage }: UsersTableProps) {
  const { t } = useTranslation();

  if (users.length === 0) {
    return <p className="users-empty">{t('users.empty')}</p>;
  }

  return (
    <table className="users-table">
      <caption className="visually-hidden">{t('users.title')}</caption>
      <thead>
        <tr>
          <th scope="col">{t('users.columns.email')}</th>
          <th scope="col">{t('users.columns.role')}</th>
          <th scope="col">{t('users.columns.status')}</th>
          <th scope="col">{t('users.columns.createdAt')}</th>
          <th scope="col">{t('users.columns.activatedAt')}</th>
          <th scope="col">{t('users.columns.actions')}</th>
        </tr>
      </thead>
      <tbody>
        {users.map((user) => (
          <tr key={user.id} data-testid={`user-row-${user.id}`}>
            <td data-testid={`user-email-${user.id}`}>{user.email}</td>
            <td>{t(roleLabelKey(user.role))}</td>
            <td>
              <span className="status-badge" data-status={user.status}>
                {t(statusLabelKey(user.status))}
              </span>
            </td>
            <td>{formatContractDate(user['created-at'], language) ?? t('users.unknownDate')}</td>
            <td>{formatContractDate(user['activated-at'], language) ?? t('users.notApplicable')}</td>
            <td>
              <UserRowActions
                user={user}
                busy={busy}
                onManage={(patch) => {
                  return onManage(user, patch);
                }}
              />
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
