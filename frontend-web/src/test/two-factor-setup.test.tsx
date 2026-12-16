import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ModalDialog } from '../components/ModalDialog';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { SecuritySettingsPage } from '../features/auth/two-factor/pages/SecuritySettingsPage';
import { twoFactorApi } from '../features/auth/two-factor/api/two-factor-api';

/**
 * Página `/settings/security` (spec 004 US-1/US-4/US-5, WEB-01): flujo completo
 * de enrolamiento con QR renderizado desde `otpauth-uri` (stub de `qrcode`),
 * códigos de recuperación mostrados UNA sola vez (irreversibilidad en UI),
 * regeneración con segundo factor, desactivación con password + factor y el
 * `409 TwoFactorMandatory` explicado al admin.
 */
vi.mock('../features/auth/two-factor/api/two-factor-api', () => ({
  twoFactorApi: {
    setup: vi.fn(),
    activate: vi.fn(),
    regenerateRecoveryCodes: vi.fn(),
    disable: vi.fn(),
  },
}));

// Stub de `qrcode` (D9): en jsdom no hay canvas real; el QR se pinta desde un
// data-URL fijo y lo que se verifica es que el componente lo renderiza.
const QR_DATA_URL = 'data:image/png;base64,QRFAKE';
vi.mock('qrcode', () => ({
  toDataURL: vi.fn(() => Promise.resolve(QR_DATA_URL)),
}));

const setupMock = vi.mocked(twoFactorApi.setup);
const activateMock = vi.mocked(twoFactorApi.activate);
const regenerateMock = vi.mocked(twoFactorApi.regenerateRecoveryCodes);
const disableMock = vi.mocked(twoFactorApi.disable);

const SECRET = 'JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP';
const OTPAUTH_URI = `otpauth://totp/Fixedfy:admin@fixedfy.test?secret=${SECRET}&issuer=Fixedfy`;
const CODES = Array.from({ length: 10 }, (_v, i) => `RCDEF-${String(i).padStart(5, '0')}`);
const NEW_CODES = Array.from({ length: 10 }, (_v, i) => `RNNEW-${String(i).padStart(5, '0')}`);

function renderPage() {
  return render(
    <MemoryRouter initialEntries={['/settings/security']}>
      <Routes>
        <Route path="/settings/security" element={<SecuritySettingsPage />} />
        <Route path="/login" element={<div data-testid="login-route" />} />
      </Routes>
    </MemoryRouter>,
  );
}

beforeEach(() => {
  setupMock.mockReset();
  activateMock.mockReset();
  regenerateMock.mockReset();
  disableMock.mockReset();
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-test',
    passwordChangeRequired: false,
    twoFactorRequired: false,
    twoFactorEnabled: false,
    twoFactorChallenge: null,
  });
});

describe('SecuritySettingsPage — enrolamiento (US-1)', () => {
  it('sin sesión redirige a /login', () => {
    useAuthStore.setState({ accessToken: null, status: 'anonymous' });
    renderPage();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
  });

  it('muestra el estado «No activada» y el botón de activar', () => {
    renderPage();
    expect(
      screen.getByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();
    expect(screen.getByText('No activada')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Activar 2FA' })).toBeEnabled();
  });

  it('setup renderiza el QR desde otpauth-uri y el secreto en claro (una sola vista)', async () => {
    setupMock.mockResolvedValue({ secret: SECRET, otpauthUri: OTPAUTH_URI });
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Activar 2FA' }));

    const image = await screen.findByRole('img', {
      name: 'Código QR con la configuración de la aplicación de autenticación',
    });
    // La URI otpauth (con el secreto) alimenta `qrcode`; el PNG solo vive en
    // memoria como data-URL del img.
    expect(image).toHaveAttribute('src', QR_DATA_URL);
    expect(screen.getByText(SECRET)).toBeInTheDocument();
  });

  it('si el QR falla queda visible la clave manual (no se pierde el flujo)', async () => {
    const { toDataURL } = await import('qrcode');
    vi.mocked(toDataURL).mockRejectedValueOnce(new Error('sin canvas'));
    setupMock.mockResolvedValue({ secret: SECRET, otpauthUri: OTPAUTH_URI });
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Activar 2FA' }));

    expect(await screen.findByText(/No se pudo generar el QR/i)).toBeInTheDocument();
    expect(screen.getByText(SECRET)).toBeInTheDocument();
  });

  it('activación correcta muestra los 10 códigos UNA vez; cerrar los destruye (irreversible en UI)', async () => {
    useAuthStore.setState({ twoFactorRequired: true }); // admin gateado: activar lo libera
    setupMock.mockResolvedValue({ secret: SECRET, otpauthUri: OTPAUTH_URI });
    activateMock.mockResolvedValue({ recoveryCodes: CODES });
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Activar 2FA' }));
    await screen.findByRole('img');

    fireEvent.change(screen.getByLabelText('Código de 6 dígitos'), { target: { value: '123456' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar y activar' }));

    const list = await screen.findByRole('list', { name: 'Lista de códigos de recuperación' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(10);
    expect(screen.getByText(CODES[0] ?? '')).toBeInTheDocument();
    // Gate liberado en el store al activar (la autoridad sigue siendo la BD).
    expect(useAuthStore.getState()).toMatchObject({ twoFactorRequired: false, twoFactorEnabled: true });

    // El cierre exige confirmar la guarda (checkbox) y es definitivo.
    const close = screen.getByRole('button', { name: 'Entendido, cerrar' });
    expect(close).toBeDisabled();
    fireEvent.click(screen.getByLabelText('He guardado mis códigos de recuperación en un lugar seguro'));
    expect(close).toBeEnabled();
    fireEvent.click(close);

    expect(screen.queryByRole('list')).not.toBeInTheDocument();
    for (const code of CODES) {
      expect(screen.queryByText(code)).not.toBeInTheDocument();
    }
    expect(screen.getByText('Verificación en dos pasos activada correctamente.')).toBeInTheDocument();
    // Reintentar revelar los códigos desde la UI no es posible: desaparecieron
    // del DOM y del estado del componente.
    fireEvent.click(screen.getByRole('button', { name: 'Regenerar códigos' }));
    expect(screen.queryByText(CODES[0] ?? '')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancelar' }));
  });

  it('un TOTP inválido (400) es reintentable en el formulario', async () => {
    setupMock.mockResolvedValue({ secret: SECRET, otpauthUri: OTPAUTH_URI });
    activateMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorCodeInvalid', status: 400 }));
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Activar 2FA' }));
    await screen.findByRole('img');
    fireEvent.change(screen.getByLabelText('Código de 6 dígitos'), { target: { value: '000000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar y activar' }));

    expect(await screen.findByText('El código no es válido o ya fue usado.')).toBeInTheDocument();
    expect(screen.getByLabelText('Código de 6 dígitos')).toBeInTheDocument();
  });

  it('cancelar configuración descarta el enrolamiento en pantalla', async () => {
    setupMock.mockResolvedValue({ secret: SECRET, otpauthUri: OTPAUTH_URI });
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Activar 2FA' }));
    await screen.findByRole('img');
    fireEvent.click(screen.getByRole('button', { name: 'Cancelar configuración' }));

    expect(screen.queryByRole('img')).not.toBeInTheDocument();
    expect(screen.getByText('Se ha cancelado la configuración pendiente.')).toBeInTheDocument();
  });

  it('409 TwoFactorAlreadyEnabled alinea el estado sin exponer secretos (sondeo de la UI)', async () => {
    setupMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorAlreadyEnabled', status: 409 }));
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Activar 2FA' }));

    expect(
      await screen.findByText('Tu cuenta ya tiene la verificación en dos pasos activada.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Activada')).toBeInTheDocument();
    expect(useAuthStore.getState().twoFactorEnabled).toBe(true);
  });
});

describe('SecuritySettingsPage — códigos y desactivación (US-4/US-5)', () => {
  beforeEach(() => {
    useAuthStore.setState({ twoFactorEnabled: true });
  });

  it('regenerar exige segundo factor y muestra el bloque NUEVO una sola vez', async () => {
    regenerateMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorCodeInvalid', status: 400 }));
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Regenerar códigos' }));
    const dialog = await screen.findByRole('dialog');
    // Vacío → requerido; formato imposible → zod local; y ni un call al backend
    // (la validación del resolver es asíncrona: consultas findBy*).
    fireEvent.click(within(dialog).getByRole('button', { name: 'Generar códigos nuevos' }));
    expect(
      await within(dialog).findByText('Introduce un código de verificación.'),
    ).toBeInTheDocument();
    fireEvent.change(within(dialog).getByLabelText('Código actual (6 dígitos o de recuperación)'), {
      target: { value: 'no-valido' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Generar códigos nuevos' }));
    expect(
      await within(dialog).findByText(
        'Introduce un código de 6 dígitos o de recuperación (formato XXXXX-XXXXX).',
      ),
    ).toBeInTheDocument();
    expect(regenerateMock).not.toHaveBeenCalled();

    // Código válido pero rechzado por el server (400) → error en el campo, reintentable.
    fireEvent.change(within(dialog).getByLabelText('Código actual (6 dígitos o de recuperación)'), {
      target: { value: '123456' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Generar códigos nuevos' }));
    expect(await within(dialog).findByText('El código no es válido o ya fue usado.')).toBeInTheDocument();

    // Tras el 400 el campo se limpia (no reenviar un código usado): reintroducir.
    regenerateMock.mockResolvedValue({ recoveryCodes: NEW_CODES });
    fireEvent.change(within(dialog).getByLabelText('Código actual (6 dígitos o de recuperación)'), {
      target: { value: '654321' },
    });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Generar códigos nuevos' }));

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });
    const list = await screen.findByRole('list', { name: 'Lista de códigos de recuperación' });
    expect(within(list).getByText(NEW_CODES[0] ?? '')).toBeInTheDocument();
  });

  it('desactivar confirma en dos pasos (modal--danger) y marca 2FA fuera', async () => {
    disableMock.mockResolvedValue(undefined);
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Desactivar 2FA' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog.parentElement).toHaveClass('modal--danger');
    expect(dialog).toHaveAttribute('data-confirm-step', '1');

    fireEvent.click(within(dialog).getByRole('button', { name: 'Continuar' }));
    const form = await screen.findByRole('dialog');
    expect(form).toHaveAttribute('data-confirm-step', '2');

    fireEvent.change(within(form).getByLabelText('Contraseña actual'), {
      target: { value: 'Admin123!' },
    });
    fireEvent.change(within(form).getByLabelText('Código de verificación'), {
      target: { value: '123456' },
    });
    fireEvent.click(within(form).getByRole('button', { name: 'Confirmar desactivación' }));

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });
    expect(disableMock).toHaveBeenCalledWith('Admin123!', '123456');
    expect(screen.getByText('Verificación en dos pasos desactivada.')).toBeInTheDocument();
    expect(screen.getByText('No activada')).toBeInTheDocument();
    expect(useAuthStore.getState().twoFactorEnabled).toBe(false);
  });

  it('admin activo recibe 409 TwoFactorMandatory explicado y 2FA sigue activada', async () => {
    disableMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorMandatory', status: 409 }));
    renderPage();

    fireEvent.click(screen.getByRole('button', { name: 'Desactivar 2FA' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Continuar' }));

    fireEvent.change(screen.getByLabelText('Contraseña actual'), { target: { value: 'Admin123!' } });
    fireEvent.change(screen.getByLabelText('Código de verificación'), { target: { value: '123456' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar desactivación' }));

    expect(
      await screen.findByText(
        'Los administradores no pueden desactivar la verificación en dos pasos.',
      ),
    ).toBeInTheDocument();
    expect(useAuthStore.getState().twoFactorEnabled).toBe(true);
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('el gate notificado muestra el aviso de obligación mientras persiste', () => {
    useAuthStore.setState({ twoFactorRequired: true, twoFactorEnabled: false });
    renderPage();
    expect(
      screen.getByText(
        'Debes activar la verificación en dos pasos para usar tu cuenta de administrador. Continúa en la pantalla de seguridad.',
      ),
    ).toBeInTheDocument();
  });
});

describe('ModalDialog — contrato de accesibilidad (WEB-00/D10, reutilizable en T8)', () => {
  function renderModal() {
    const onClose = vi.fn();
    render(
      <ModalDialog titleId="t-modal" title="Ventana de prueba" onClose={onClose} danger confirmStep={1}>
        <p>contenido</p>
      </ModalDialog>,
    );
    return onClose;
  }

  it('expone role=dialog con foco inicial, aria-labelledby y variante danger', () => {
    renderModal();
    const dialog = screen.getByRole('dialog', { name: 'Ventana de prueba' });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(dialog).toHaveAttribute('data-confirm-step', '1');
    expect(dialog.closest('.modal')).toHaveClass('modal--danger');
    expect(dialog).toHaveFocus();
  });

  it('cierra con Escape y con click en el overlay (no desde el diálogo)', () => {
    const onClose = renderModal();

    fireEvent.keyDown(document, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);

    // Click dentro del diálogo: no cierra.
    fireEvent.click(screen.getByText('contenido'));
    expect(onClose).toHaveBeenCalledTimes(1);

    // Click en el overlay: cierra.
    fireEvent.click(document.querySelector('.modal') as HTMLElement);
    expect(onClose).toHaveBeenCalledTimes(2);
  });

  it('el botón de cierre tiene aria-label traducido', () => {
    const onClose = renderModal();
    fireEvent.click(screen.getByRole('button', { name: 'Cerrar ventana' }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
