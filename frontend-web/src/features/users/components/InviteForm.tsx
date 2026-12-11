import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { passwordPolicySchema } from '../../../lib/password-policy';
import { AuthApiError, toAuthApiError } from '../../auth/api/auth-errors';
import { USER_ROLES } from '../api/users-api';
import { userErrorKey } from '../api/users-errors';
import { useInviteUser } from '../hooks/use-users';
import { USER_ROLE_VALUES } from './user-labels';

const inviteSchema = z.object({
  email: z.email({ error: 'users.validation.emailInvalid' }),
  role: z.enum(USER_ROLES, { error: 'users.validation.roleRequired' }),
  initialPassword: passwordPolicySchema('users.validation.passwordRequired'),
});

type InviteFormValues = z.infer<typeof inviteSchema>;

const INVITE_FIELDS = ['email', 'role', 'initialPassword'] as const;

/**
 * Formulario de invitación (spec 003 US-5, D2): el Admin fija email, rol y
 * contraseña temporal. Política de contraseña ESPEJO local (UX; la autoridad es
 * Domain) + manejo de errores del servidor vía React Query: `400` (validación /
 * WeakPassword), `409` EmailNotAvailable (genérico, F-01) y `403`. El email del
 * cuerpo es el input del propio Admin (contacto, no secreto): no se loguea ni se
 * copia al estado de error.
 */
export function InviteForm() {
  const { t } = useTranslation();
  const invite = useInviteUser();
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const [justInvited, setJustInvited] = useState<string | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    reset,
    setFocus,
    formState: { errors },
  } = useForm<InviteFormValues>({
    resolver: zodResolver(inviteSchema),
    defaultValues: { email: '', role: undefined, initialPassword: '' },
  });

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  const onSubmit = async (values: InviteFormValues): Promise<void> => {
    setServerError(null);
    setJustInvited(null);
    try {
      const created = await invite.mutateAsync({
        email: values.email,
        role: values.role,
        initialPassword: values.initialPassword,
      });
      setJustInvited(created.email);
      reset({ email: '', role: undefined, initialPassword: '' });
    } catch (cause) {
      setServerError(toAuthApiError(cause));
    }
  };

  const onInvalid = (formErrors: FieldErrors<InviteFormValues>): void => {
    const firstInvalid = INVITE_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const emailError = errors.email?.message;
  const roleError = errors.role?.message;
  const passwordError = errors.initialPassword?.message;
  const isSubmitting = invite.isPending;

  return (
    <form
      className="invite-form"
      noValidate
      aria-labelledby="invite-form-title"
      onSubmit={(event) => {
        void handleSubmit(onSubmit, onInvalid)(event);
      }}
    >
      <h2 id="invite-form-title">{t('users.inviteTitle')}</h2>

      {serverError !== null && (
        <div className="form-alert" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(userErrorKey(serverError.code))}</p>
        </div>
      )}

      {justInvited !== null && (
        <div className="form-success" role="status">
          <p>{t('users.inviteSuccess')}</p>
        </div>
      )}

      <div className="form-field">
        <label htmlFor="invite-email">{t('users.email')}</label>
        <input
          id="invite-email"
          type="email"
          autoComplete="off"
          inputMode="email"
          aria-invalid={emailError !== undefined}
          aria-describedby={emailError !== undefined ? 'invite-email-error' : undefined}
          {...register('email')}
        />
        {emailError !== undefined && (
          <p id="invite-email-error" className="field-error">
            {t(emailError)}
          </p>
        )}
      </div>

      <div className="form-field">
        <label htmlFor="invite-role">{t('users.role.label')}</label>
        <select
          id="invite-role"
          aria-invalid={roleError !== undefined}
          aria-describedby={roleError !== undefined ? 'invite-role-error' : undefined}
          {...register('role')}
        >
          <option value="">{t('users.rolePlaceholder')}</option>
          {USER_ROLE_VALUES.map((role) => (
            <option key={role} value={role}>
              {t(`users.role.${role}`)}
            </option>
          ))}
        </select>
        {roleError !== undefined && (
          <p id="invite-role-error" className="field-error">
            {t(roleError)}
          </p>
        )}
      </div>

      <div className="form-field">
        <label htmlFor="invite-password">{t('users.initialPassword')}</label>
        <input
          id="invite-password"
          type="password"
          autoComplete="new-password"
          aria-invalid={passwordError !== undefined}
          aria-describedby={passwordError !== undefined ? 'invite-password-error' : undefined}
          {...register('initialPassword')}
        />
        {passwordError !== undefined && (
          <p id="invite-password-error" className="field-error">
            {t(passwordError)}
          </p>
        )}
        <p className="form-hint">{t('passwordPolicy.hint')}</p>
      </div>

      <button type="submit" className="invite-submit" disabled={isSubmitting}>
        {isSubmitting ? t('users.inviting') : t('users.invite')}
      </button>
    </form>
  );
}
