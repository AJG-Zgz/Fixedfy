import { useEffect, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { isUserRole, type ManageUserPatch, type UserListItem } from '../api/users-api';
import { canChangeRole, canDeactivate, canActivate, USER_ROLE_VALUES } from './user-labels';

interface UserRowActionsProps {
  readonly user: UserListItem;
  /** Verdadero mientras hay una mutación en curso: congela todos los controles. */
  readonly busy: boolean;
  /** Aplica el parche (activar/desactivar/rol); devuelve `true` si fue aceptado. */
  readonly onManage: (patch: ManageUserPatch) => Promise<boolean>;
}

/**
 * Acciones de gestión por fila (spec 003 US-5): activar, desactivar (con
 * confirmación inline por ser destructiva — pierde acceso inmediato, US-4) y
 * cambiar rol. El backend es la autoridad de permisos y re-valida las
 * transiciones; aquí solo se ofrecen acciones válidas según `status`. Los
 * errores (`409 SelfManagement`, `422 LastActiveAdmin`, `404`, `403`) los eleva
 * el padre para mostrarlos traducidos y centralizados.
 */
export function UserRowActions({ user, busy, onManage }: UserRowActionsProps) {
  const { t } = useTranslation();
  const roleSelectId = useId();
  const [roleDraft, setRoleDraft] = useState<string>(user.role);
  const [confirmingDeactivate, setConfirmingDeactivate] = useState(false);

  // Si la fila se refresca (tras invalidar la consulta), el borrador sigue al rol real.
  useEffect(() => {
    setRoleDraft(user.role);
  }, [user.role]);

  const roleChanged = isUserRole(roleDraft) && roleDraft !== user.role;

  const runManage = async (patch: ManageUserPatch): Promise<void> => {
    const ok = await onManage(patch);
    if (ok) {
      setConfirmingDeactivate(false);
    }
  };

  const submitRole = (): void => {
    if (!isUserRole(roleDraft)) {
      return;
    }
    // `roleDraft` ya está narrowing a UserRole por el guard anterior.
    void runManage({ role: roleDraft });
  };

  return (
    <div className="user-row-actions">
      {canActivate(user) && (
        <button type="button" className="user-action user-action--activate" disabled={busy} onClick={() => void runManage({ status: 'active' })}>
          {t('users.activate')}
        </button>
      )}

      {canDeactivate(user) && !confirmingDeactivate && (
        <button
          type="button"
          className="user-action user-action--deactivate"
          disabled={busy}
          onClick={() => {
            setConfirmingDeactivate(true);
          }}
        >
          {t('users.deactivate')}
        </button>
      )}

      {canDeactivate(user) && confirmingDeactivate && (
        <span className="user-action-confirm" role="group" aria-label={t('users.deactivate')}>
          <span>{t('users.deactivateConfirm')}</span>
          <button
            type="button"
            className="user-action user-action--danger"
            disabled={busy}
            onClick={() => void runManage({ status: 'deactivated' })}
          >
            {t('users.confirm')}
          </button>
          <button
            type="button"
            className="user-action user-action--cancel"
            disabled={busy}
            onClick={() => {
              setConfirmingDeactivate(false);
            }}
          >
            {t('users.cancel')}
          </button>
        </span>
      )}

      {canChangeRole(user) && (
        <span className="user-role-change">
          <label htmlFor={roleSelectId} className="visually-hidden">
            {t('users.role.label')}
          </label>
          <select
            id={roleSelectId}
            value={roleDraft}
            disabled={busy}
            onChange={(event) => {
              setRoleDraft(event.target.value);
            }}
          >
            {USER_ROLE_VALUES.map((role) => (
              <option key={role} value={role}>
                {t(`users.role.${role}`)}
              </option>
            ))}
          </select>
          <button type="button" className="user-action" disabled={busy || !roleChanged} onClick={submitRole}>
            {t('users.applyRole')}
          </button>
        </span>
      )}
    </div>
  );
}
