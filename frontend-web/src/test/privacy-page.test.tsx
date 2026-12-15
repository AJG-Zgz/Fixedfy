import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { PrivacySettingsPage } from '../features/privacy/pages/PrivacySettingsPage';
import { privacyApi, type PrivacyExportResult } from '../features/privacy/api/privacy-api';

/**
 * Página `/settings/privacy` + modal de borrado (spec 004 US-7, WEB-02/T8):
 * export RGPD (blob → descarga con nombre del server, estados de error
 * traducidos con `Retry-After`) y borrado de cuenta en DOS pasos sobre el
 * patrón `.modal--danger[data-confirm-step]` de WEB-01: paso 1 sin campos ni
 * llamadas, paso 2 con password obligatorio y código opcional (limitación MVP:
 * no hay lectura del estado 2FA). El `204` cierra la sesión local con el patrón
 * de `auth-store.logout` y navega a la pantalla pública `cuenta eliminada`.
 */
vi.mock('../features/privacy/api/privacy-api', () => ({
  privacyApi: {
    exportData: vi.fn(),
    deleteAccount: vi.fn(),
  },
}));

const exportMock = vi.mocked(privacyApi.exportData);
const deleteMock = vi.mocked(privacyApi.deleteAccount);

const logoutMock = vi.fn((): Promise<void> => Promise.resolve());

function renderPage() {
  return render(
    <MemoryRouter initialEntries={['/settings/privacy']}>
      <Routes>
        <Route path="/settings/privacy" element={<PrivacySettingsPage />} />
        <Route path="/account-deleted" element={<div data-testid="deleted-route" />} />
        <Route path="/login" element={<div data-testid="login-route" />} />
      </Routes>
    </MemoryRouter>,
  );
}

/** Abre el modal de borrado y avanza del paso 1 (advertencia) al paso 2 (form). */
function openStep2() {
  fireEvent.click(screen.getByRole('button', { name: 'Eliminar mi cuenta…' }));
  const step1 = screen.getByRole('dialog');
  fireEvent.click(within(step1).getByRole('button', { name: 'Continuar' }));
  return screen.getByRole('dialog');
}

beforeEach(() => {
  exportMock.mockReset();
  deleteMock.mockReset();
  logoutMock.mockClear();
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-test',
    passwordChangeRequired: false,
    twoFactorRequired: false,
    twoFactorEnabled: false,
    twoFactorChallenge: null,
    logout: logoutMock,
  });
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('PrivacySettingsPage — export RGPD (US-7)', () => {
  it('sin sesión redirige a /login (ruta del shell autenticado)', () => {
    useAuthStore.setState({ accessToken: null, status: 'anonymous' });
    renderPage();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
  });

  it('exporta: descarga el blob con el nombre del server y confirma en pantalla', async () => {
    const createSpy = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:export');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const clickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);
    const blob = new Blob(['{"profile":{}}'], { type: 'application/json' });
    exportMock.mockResolvedValue({ blob, filename: 'fixedfy-data-20261215.json' });

    renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Descargar mis datos' }));

    expect(
      await screen.findByText('La descarga ha comenzado. Revisa la carpeta de descargas de tu navegador.'),
    ).toBeInTheDocument();
    expect(clickSpy).toHaveBeenCalledTimes(1);
    const anchor = clickSpy.mock.instances[0] as HTMLAnchorElement;
    expect(anchor.download).toBe('fixedfy-data-20261215.json');
    expect(createSpy).toHaveBeenCalledTimes(1);
    // El blob NO se interpreta ni se guarda en estado: solo pasó a la descarga.
    expect(exportMock).toHaveBeenCalledTimes(1);
  });

  it('mientras se prepara la descarga el botón está disabled + aria-busy', () => {
    // Promise pendiente adrede: se verifica solo el estado ocupado del botón.
    exportMock.mockReturnValue(new Promise<PrivacyExportResult>(() => undefined));

    renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Descargar mis datos' }));

    const button = screen.getByRole('button', { name: 'Preparando la descarga…' });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('aria-busy', 'true');
    // La promesa queda pendiente a propósito: el test termina con el botón busy
    // (no hay efectos secundarios que limpiar: la exportación nunca se resolvió).
  });

  it('429 se traduce con el Retry-After de la cabecera', async () => {
    exportMock.mockRejectedValue(
      new AuthApiError({ code: 'RateLimitExceeded', status: 429, retryAfterSeconds: 90 }),
    );

    renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Descargar mis datos' }));

    expect(
      await screen.findByText(
        'Has solicitado demasiadas exportaciones recientemente. Espera antes de volver a intentarlo.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Podrás reintentar en 90 s.')).toBeInTheDocument();
  });

  it('401 informa de sesión no válida (a diferencia del borrado, no de la contraseña)', async () => {
    exportMock.mockRejectedValue(new AuthApiError({ code: 'InvalidCredentials', status: 401 }));

    renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Descargar mis datos' }));

    expect(
      await screen.findByText(
        'Tu sesión ya no es válida. Inicia sesión de nuevo para exportar tus datos.',
      ),
    ).toBeInTheDocument();
  });
});

describe('PrivacySettingsPage — borrado de cuenta (US-7, modal dos pasos)', () => {
  it('el paso 1 solo advierte: sin campos y sin ninguna llamada al backend', () => {
    renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Eliminar mi cuenta…' }));

    const dialog = screen.getByRole('dialog');
    expect(dialog.parentElement).toHaveClass('modal--danger');
    expect(dialog).toHaveAttribute('data-confirm-step', '1');
    // En el paso 1 NO se puede borrar: no hay formulario ni confirmación directa.
    expect(within(dialog).queryByRole('button', { name: 'Eliminar mi cuenta definitivamente' })).toBeNull();
    expect(within(dialog).queryByLabelText('Contraseña actual')).toBeNull();
    expect(deleteMock).not.toHaveBeenCalled();

    // Cancelar cierra sin efectos.
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancelar' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(deleteMock).not.toHaveBeenCalled();
  });

  it('el paso 2 exige contraseña: vacío es error local, sin llamada al backend', async () => {
    renderPage();
    const form = openStep2();
    expect(form).toHaveAttribute('data-confirm-step', '2');

    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(
      await within(form).findByText('Introduce tu contraseña para confirmar el borrado.'),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Contraseña actual')).toHaveAttribute('aria-invalid', 'true');
    expect(deleteMock).not.toHaveBeenCalled();
  });

  it('rechaza formatos imposibles de código sin llamar al backend (zod local)', async () => {
    renderPage();
    const form = openStep2();

    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.change(within(form).getByLabelText('Código de verificación'), {
      target: { value: 'no-valido' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(
      await within(form).findByText(
        'Introduce un código de 6 dígitos o de recuperación (formato XXXXX-XXXXX), o déjalo vacío si no tienes 2FA.',
      ),
    ).toBeInTheDocument();
    expect(deleteMock).not.toHaveBeenCalled();
  });

  it('flujo completo: 204 → logout local → pantalla pública de cuenta eliminada', async () => {
    deleteMock.mockResolvedValue(undefined);
    renderPage();

    const form = openStep2();
    // MVP: sin lectura del estado 2FA, el código queda vacío (cuenta sin factor).
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(await screen.findByTestId('deleted-route')).toBeInTheDocument();
    expect(deleteMock).toHaveBeenCalledWith('Admin123!', null);
    expect(logoutMock).toHaveBeenCalledTimes(1);
  });

  it('con 2FA enviado: password + código viajan al borrado', async () => {
    deleteMock.mockResolvedValue(undefined);
    renderPage();

    const form = openStep2();
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.change(within(form).getByLabelText('Código de verificación'), {
      target: { value: '123456' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(await screen.findByTestId('deleted-route')).toBeInTheDocument();
    expect(deleteMock).toHaveBeenCalledWith('Admin123!', '123456');
  });

  it('401 InvalidCredentials marca el campo de contraseña (reintentable)', async () => {
    deleteMock.mockRejectedValue(new AuthApiError({ code: 'InvalidCredentials', status: 401 }));
    renderPage();

    const form = openStep2();
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'mala' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(await within(form).findByText('La contraseña no es correcta.')).toBeInTheDocument();
    expect(screen.getByLabelText('Contraseña actual')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('400 TwoFactorCodeInvalid marca el campo de código (caso MVP: factor no introducido)', async () => {
    deleteMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorCodeInvalid', status: 400 }));
    renderPage();

    const form = openStep2();
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(
      await within(form).findByText(/falta porque tu cuenta tiene 2FA activado/),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Código de verificación')).toHaveAttribute('aria-invalid', 'true');
  });

  it('422 LastActiveAdmin se explica en un banner (transferir rol antes de borrarse)', async () => {
    deleteMock.mockRejectedValue(new AuthApiError({ code: 'LastActiveAdmin', status: 422 }));
    renderPage();

    const form = openStep2();
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(
      await within(form).findByText(/eres el último administrador activo de la organización/),
    ).toBeInTheDocument();
    expect(within(form).getByRole('alert')).toHaveClass('alert--danger');
    expect(logoutMock).not.toHaveBeenCalled();
  });

  it('429 muestra el Retry-After traducido bajo el banner de error', async () => {
    deleteMock.mockRejectedValue(
      new AuthApiError({ code: 'RateLimitExceeded', status: 429, retryAfterSeconds: 3600 }),
    );
    renderPage();

    const form = openStep2();
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    expect(
      await within(form).findByText('Has intentado eliminar tu cuenta demasiadas veces. Espera antes de volver a intentarlo.'),
    ).toBeInTheDocument();
    expect(within(form).getByText('Podrás reintentar el borrado en 3600 s.')).toHaveClass(
      'alert__retry',
    );
  });

  it('un código de recuperación válido (xxxxx-xxxxx) se acepta y se envía', async () => {
    deleteMock.mockResolvedValue(undefined);
    renderPage();

    const form = openStep2();
    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.change(within(form).getByLabelText('Código de verificación'), {
      target: { value: 'abcde-12345' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Eliminar mi cuenta definitivamente' }));

    await waitFor(() => {
      expect(deleteMock).toHaveBeenCalledWith('Admin123!', 'abcde-12345');
    });
  });
});
