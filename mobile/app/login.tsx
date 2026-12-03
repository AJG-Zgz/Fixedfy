import React from 'react';

import { useSession } from '@/features/auth/session-context';
import { LoginScreen } from '@/screens/login-screen';

/**
 * Ruta `/login` (spec 002 T6.3). La lógica vive en `src/screens/login-screen`
 * para poder testearla sin el runtime de rutas; aquí solo se conecta el login
 * con el provider de sesión (la navegación la resuelve `SessionGate`).
 */
export default function LoginRoute() {
  const { signIn } = useSession();
  return (
    <LoginScreen
      onSubmit={(email, password) => signIn({ email, password })}
    />
  );
}
