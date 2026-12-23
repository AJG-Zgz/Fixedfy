import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { notificationsApi, type NotificationItem } from '../features/notifications/api/notifications-api';
import { renderAppAt } from './render-app';

/**
 * Campana + feed de notificaciones en el shell (spec 009 T4, US-4). Harness de
 * `incidents-nav.test.tsx`: render del `App` completo con auth en memoria y la
 * capa API mockeada (sin red). Se verifica: badge con unread-count (y 99+),
 * nombre accesible con contador, apertura del panel (región, feed traducido,
 * reference solo si viene, fallback de tipo), marcado → POST read +
 * invalidación de badge y feed, 404 tolerado sin mensaje, error de marcado no
 * 404, estados vacío/error/reintento, «Cargar más» con página 2, Escape con
 * devolución de foco, y campana ausente sin sesión.
 */
vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    verifyTwoFactor: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
    changeOwnPassword: vi.fn(),
  },
}));

vi.mock('../features/notifications/api/notifications-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/notifications/api/notifications-api')>();
  return {
    ...actual,
    notificationsApi: {
      getUnreadCount: vi.fn(),
      listNotifications: vi.fn(),
      markAsRead: vi.fn(),
    },
  };
});

const refreshMock = vi.mocked(authApi.refresh);
const unreadMock = vi.mocked(notificationsApi.getUnreadCount);
const listMock = vi.mocked(notificationsApi.listNotifications);
const markMock = vi.mocked(notificationsApi.markAsRead);

const AUTHENTICATED = {
  accessToken: 'jwt',
  status: 'authenticated',
  sessionId: 'sess-notif',
  passwordChangeRequired: false,
  twoFactorRequired: false,
  twoFactorEnabled: false,
  twoFactorChallenge: null,
} as const;

function feedPage(items: readonly NotificationItem[], page = 1, totalCount = items.length) {
  return { items, page, pageSize: 10, totalCount };
}

const UNREAD_ASSIGNED: NotificationItem = {
  id: 'n-1',
  type: 'incident-assigned',
  channel: 'in-app',
  status: 'sent',
  'occurred-at': new Date(Date.now() - 30_000).toISOString(),
};

const READ_COMMENTED: NotificationItem = {
  id: 'n-2',
  type: 'incident-commented',
  channel: 'in-app',
  status: 'sent',
  'read-at': '2026-12-23T10:00:00Z',
  'occurred-at': '2026-12-23T09:00:00Z',
};

const READ_CREATED_WITH_REF: NotificationItem = {
  id: 'n-3',
  type: 'incident-created',
  channel: 'in-app',
  status: 'sent',
  reference: 'INC-000042',
  'read-at': '2026-12-23T09:10:00Z',
  'occurred-at': '2026-12-23T08:00:00Z',
};

// Tipo fuera del catálogo (contrato defensivo): cae a `notifications.types.unknown`.
const READ_UNKNOWN_TYPE: NotificationItem = {
  id: 'n-4',
  channel: 'in-app',
  status: 'sent',
  'read-at': '2026-12-23T09:20:00Z',
  'occurred-at': '2026-12-23T09:00:00Z',
};

beforeEach(() => {
  refreshMock.mockReset();
  refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));
  unreadMock.mockReset();
  listMock.mockReset();
  markMock.mockReset();
  unreadMock.mockResolvedValue(0);
  listMock.mockResolvedValue(feedPage([]));
  markMock.mockResolvedValue(undefined);
  useAuthStore.setState({
    ...AUTHENTICATED,
    accessToken: null,
    status: 'anonymous',
    sessionId: null,
  });
});

describe('campana de notificaciones (spec 009 T4)', () => {
  it('sesión anónima: no hay campana ni consultas de notificaciones', () => {
    renderAppAt('/');

    expect(screen.queryByRole('button', { name: /Notificaciones/u })).not.toBeInTheDocument();
    expect(unreadMock).not.toHaveBeenCalled();
  });

  it('con sesión muestra la campana con badge y nombre accesible con el contador', async () => {
    unreadMock.mockResolvedValue(3);
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    const bell = await screen.findByRole('button', {
      name: 'Notificaciones — 3 notificaciones sin leer',
    });
    expect(bell).toBeVisible();
    expect(within(bell).getByText('3')).toBeInTheDocument();
    expect(bell).toHaveAttribute('aria-expanded', 'false');
  });

  it('badge vacío sin no leídas', async () => {
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    const bell = await screen.findByRole('button', { name: 'Notificaciones' });
    expect(within(bell).queryByText('0')).not.toBeInTheDocument();
  });

  it('badge topado a 99+ para contadores grandes', async () => {
    unreadMock.mockResolvedValue(120);
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    const bell = await screen.findByRole('button', {
      name: 'Notificaciones — 120 notificaciones sin leer',
    });
    expect(within(bell).getByText('99+')).toBeInTheDocument();
  });

  it('un fallo del contador no rompe el header: campana sin badge', async () => {
    unreadMock.mockRejectedValue(new AuthApiError({ code: 'Unknown', status: 500 }));
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    const bell = await screen.findByRole('button', { name: 'Notificaciones' });
    expect(bell).toBeVisible();
    expect(bell.querySelector('.notifications__badge')).toBeNull();
  });

  it('abrir el panel pide el feed y traduce tipos, reference y estado leído/no leído', async () => {
    unreadMock.mockResolvedValue(1);
    listMock.mockResolvedValue(
      feedPage([UNREAD_ASSIGNED, READ_COMMENTED, READ_CREATED_WITH_REF, READ_UNKNOWN_TYPE]),
    );
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', {
      name: 'Notificaciones — 1 notificación sin leer',
    }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    expect(panel).toHaveFocus();
    await within(panel).findByText('Incidencia asignada');
    await within(panel).findByText('Nuevo comentario');
    // `reference` SOLO donde el contrato la trae.
    await within(panel).findByText('INC-000042');
    // Tipo desconocido → fallback traducido, nunca el string crudo del cable.
    await within(panel).findByText('Notificación');
    // Un solo item no leído es botón de marcado; los leídos no tienen acción.
    await waitFor(() => {
      const markButtons = within(panel).getAllByRole('button');
      expect(markButtons).toHaveLength(1);
      expect(markButtons[0]).toHaveAccessibleName('Incidencia asignada — marcar como leída');
    });
    const markButton = within(panel).getByRole('button', {
      name: 'Incidencia asignada — marcar como leída',
    });
    expect(within(markButton).getByText('Sin leer')).toBeInTheDocument();
    expect(vi.mocked(notificationsApi.listNotifications)).toHaveBeenCalledWith({
      page: 1,
      pageSize: 10,
    });
  });

  it('marcar leída envía POST read e invalida badge y feed (el badge se retira)', async () => {
    unreadMock.mockResolvedValueOnce(1).mockResolvedValue(0);
    listMock.mockResolvedValue(feedPage([UNREAD_ASSIGNED]));
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', {
      name: 'Notificaciones — 1 notificación sin leer',
    }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    fireEvent.click(
      await within(panel).findByRole('button', { name: 'Incidencia asignada — marcar como leída' }),
    );

    await waitFor(() => {
      expect(markMock).toHaveBeenCalledWith('n-1');
    });
    // Invalidación: badge y feed se releen de la autoridad (sin optimismo).
    await waitFor(() => {
      expect(unreadMock).toHaveBeenCalledTimes(2);
      expect(listMock).toHaveBeenCalledTimes(2);
    });
    await waitFor(() => {
      expect(
        screen.queryByRole('button', { name: 'Notificaciones — 1 notificación sin leer' }),
      ).not.toBeInTheDocument();
    });
    await screen.findByRole('button', { name: 'Notificaciones' });
  });

  it('el 404 NotificationNotFound se tolera sin mensaje (el feed se relee solo)', async () => {
    listMock.mockResolvedValue(feedPage([UNREAD_ASSIGNED]));
    markMock.mockRejectedValue(new AuthApiError({ code: 'NotificationNotFound', status: 404 }));
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', { name: 'Notificaciones' }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    fireEvent.click(
      await within(panel).findByRole('button', { name: 'Incidencia asignada — marcar como leída' }),
    );

    await waitFor(() => {
      expect(markMock).toHaveBeenCalledWith('n-1');
    });
    // Relectura forzada por la invalidación, y NINGún mensaje de error al usuario.
    await waitFor(() => {
      expect(listMock).toHaveBeenCalledTimes(2);
    });
    expect(screen.queryByText('No se pudo marcar la notificación como leída.')).not.toBeInTheDocument();
  });

  it('un 409 del marcado sí muestra el error traducido', async () => {
    listMock.mockResolvedValue(feedPage([UNREAD_ASSIGNED]));
    markMock.mockRejectedValue(new AuthApiError({ code: 'NotificationInvalidTransition', status: 409 }));
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', { name: 'Notificaciones' }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    fireEvent.click(
      await within(panel).findByRole('button', { name: 'Incidencia asignada — marcar como leída' }),
    );

    expect(await within(panel).findByRole('alert')).toHaveTextContent(
      'No se pudo marcar la notificación como leída.',
    );
  });

  it('estado vacío: sin notificaciones el panel lo dice en ES', async () => {
    listMock.mockResolvedValue(feedPage([]));
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', { name: 'Notificaciones' }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    await within(panel).findByText('No tienes notificaciones.');
  });

  it('error del feed: alerta traducida + Reintentar vuelve a consultar', async () => {
    let fail = true;
    listMock.mockImplementation(() =>
      fail
        ? Promise.reject(new AuthApiError({ code: 'Unknown', status: 500 }))
        : Promise.resolve(feedPage([READ_COMMENTED])),
    );
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', { name: 'Notificaciones' }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    // El error de consulta emerge tras el agotamiento del reintento automático
    // (`retry: 1` con backoff ~1 s de `createQueryClient`): timeout ampliado.
    const alert = await within(panel).findByRole('alert', {}, { timeout: 5000 });
    expect(alert).toHaveTextContent('No se pudieron cargar las notificaciones.');

    fail = false;
    fireEvent.click(within(panel).getByRole('button', { name: 'Reintentar' }));
    expect(await within(panel).findByText('Nuevo comentario')).toBeInTheDocument();
  });

  it('«Cargar más» añade la página siguiente y desaparece al agotar el total', async () => {
    const page1 = feedPage(
      Array.from({ length: 10 }, (_, index): NotificationItem => ({
        id: `p1-${String(index)}`,
        type: 'incident-assigned',
        channel: 'in-app',
        status: 'sent',
        'read-at': '2026-12-23T10:00:00Z',
        'occurred-at': '2026-12-23T09:00:00Z',
      })),
      1,
      11,
    );
    listMock.mockImplementation(({ page }) =>
      Promise.resolve(
        page === 1
          ? page1
          : feedPage([{ ...READ_COMMENTED, id: 'p2-1' }], 2, 11),
      ),
    );
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    fireEvent.click(await screen.findByRole('button', { name: 'Notificaciones' }));
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });
    await waitFor(() => {
      expect(within(panel).getAllByRole('listitem')).toHaveLength(10);
    });

    fireEvent.click(within(panel).getByRole('button', { name: 'Cargar más' }));
    await waitFor(() => {
      expect(listMock).toHaveBeenCalledWith({ page: 2, pageSize: 10 });
    });
    await waitFor(() => {
      expect(within(panel).getAllByRole('listitem')).toHaveLength(11);
    });
    expect(within(panel).queryByRole('button', { name: 'Cargar más' })).not.toBeInTheDocument();
  });

  it('Escape cierra el panel y devuelve el foco a la campana', async () => {
    listMock.mockResolvedValue(feedPage([UNREAD_ASSIGNED]));
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/');

    const bell = await screen.findByRole('button', { name: 'Notificaciones' });
    fireEvent.click(bell);
    const panel = await screen.findByRole('region', { name: 'Notificaciones recientes' });

    fireEvent.keyDown(panel, { key: 'Escape' });

    expect(screen.queryByRole('region', { name: 'Notificaciones recientes' })).not.toBeInTheDocument();
    expect(bell).toHaveFocus();
    expect(bell).toHaveAttribute('aria-expanded', 'false');
  });
});
