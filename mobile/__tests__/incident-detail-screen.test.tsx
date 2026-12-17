/**
 * Spec 006 T6 — pantalla de detalle (`incident-detail-screen.tsx`) con hook
 * mockeado. Incluida la assert ANTI-XSS explícita (D2): una descripción
 * Markdown maliciosa (`<script>`, `<img onerror>`) se pinta como TEXTO LITERAL
 * en un `<Text>` de React Native — sin WebView, sin HTML, sin ejecución. Y la
 * ruta `app/tickets/[id].tsx`: normalización defensiva de params.
 */
import { fireEvent, render, screen, within } from '@testing-library/react-native';
import React from 'react';

import { useIncidentDetail } from '@/features/ticketing/ticketing-queries';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import { IncidentDetailScreen } from '@/screens/incident-detail-screen';
import TicketDetailRoute from '../app/tickets/[id]';
import { i18n } from '@/i18n';

jest.mock('@/features/ticketing/ticketing-queries', () => ({
  useIncidentDetail: jest.fn(),
}));

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn() };
const mockParams: { current: Record<string, string | string[]> } = { current: {} };
jest.mock('expo-router', () => ({
  useRouter: () => mockRouter,
  useLocalSearchParams: () => mockParams.current,
}));

jest.setTimeout(30000);

const detailMock = useIncidentDetail as jest.MockedFunction<typeof useIncidentDetail>;

const MALICIOUS_DESCRIPTION =
  '<script>alert(1)</script> <img src="x" onerror="alert(2)"> **negrita** literal';

const FULL_INCIDENT = {
  id: 'inc-uuid-1',
  reference: 'INC-000001',
  title: 'Impresora atascada',
  description: MALICIOUS_DESCRIPTION,
  status: 'Open',
  'category-name': 'Hardware',
  'priority-name': 'Media',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
  'updated-at': null,
};

function successState(data: Record<string, unknown>) {
  return { status: 'success' as const, data, error: null, refreshing: false, refetch: jest.fn() };
}

describe('IncidentDetailScreen (spec 006 US-3, D2 texto plano seguro)', () => {
  const originalLng = i18n.language;

  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    detailMock.mockReturnValue(successState(FULL_INCIDENT));
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('RenderCampos_completos (referencia, taxonomía, creador, fechas)', async () => {
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" onBack={jest.fn()} />);
    expect(screen.getByTestId('incident-title').children.join('')).toBe('Impresora atascada');
    expect(screen.getByTestId('incident-reference').children.join('')).toBe('INC-000001');
    expect(screen.getByTestId('incident-status').children.join('')).toBe('Abierta');
    expect(screen.getByTestId('incident-category').children.join('')).toBe('Hardware');
    expect(screen.getByTestId('incident-priority').children.join('')).toBe('Media');
    expect(screen.getByTestId('incident-reporter').children.join('')).toBe('reporter@fixedfy.test');
    expect(screen.getByTestId('incident-created').children.join('')).toBe('2026-12-16 10:00 UTC');
    expect(screen.getByTestId('incident-updated').children.join('')).toBe('Sin cambios');
  });

  it('AntiXSS_DescripcionMaliciosa_seMuestraComoTextoLiteral (sin WebView, sin HTML)', async () => {
    const tree = await render(
      <IncidentDetailScreen incidentId="inc-uuid-1" onBack={jest.fn()} />,
    );
    // La cadena hostil aparece EXACTA como texto en un único <Text> de RN.
    expect(screen.getByText(MALICIOUS_DESCRIPTION)).toBeTruthy();
    expect(screen.getAllByTestId('incident-description')).toHaveLength(1);
    // Y no hay ningún elemento que interprete contenido web en el árbol.
    const serialized = JSON.stringify(tree.toJSON());
    expect(serialized).not.toMatch(/webview/i);
    expect(serialized).not.toMatch(/"script"/i);
    // El payload sigue siendo literalidad: está presente como string plano del
    // árbol (no troceado ni ejecutado).
    expect(serialized).toContain('<script>alert(1)</script>');
  });

  it('UpdatedAt_presente → fecha UTC formateada', async () => {
    detailMock.mockReturnValue(
      successState({ ...FULL_INCIDENT, 'updated-at': '2026-12-17T08:05:00Z' }),
    );
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('incident-updated').children.join('')).toBe('2026-12-17 08:05 UTC');
  });

  it('404IncidentNotFound → mensaje uniforme + volver', async () => {
    detailMock.mockReturnValue({
      status: 'error',
      data: null,
      error: new TicketingApiError({ code: 'IncidentNotFound', status: 404 }),
      refreshing: false,
      refetch: jest.fn(),
    });
    const onBack = jest.fn();
    await render(<IncidentDetailScreen incidentId="robo" onBack={onBack} />);
    expect(
      screen.getByText('La incidencia no existe o ya no está disponible.'),
    ).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incident-detail-back'));
    expect(onBack).toHaveBeenCalledTimes(1);
  });

  it('JustCreated → banner desechable (una sola vez por visita)', async () => {
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" justCreated />);
    const banner = screen.getByTestId('incident-created-banner');
    expect(within(banner).getByText('Incidencia creada correctamente.')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incident-created-dismiss'));
    expect(screen.queryByTestId('incident-created-banner')).toBeNull();
  });

  it('Loading → indicador, sin campos', async () => {
    detailMock.mockReturnValue({
      status: 'loading',
      data: null,
      error: null,
      refreshing: false,
      refetch: jest.fn(),
    });
    await render(<IncidentDetailScreen incidentId="inc-uuid-1" />);
    expect(screen.getByTestId('incident-detail-loading')).toBeTruthy();
    expect(screen.queryByTestId('incident-title')).toBeNull();
  });
});

describe('Ruta /tickets/[id] — normalización de params', () => {
  beforeEach(async () => {
    jest.clearAllMocks();
    await i18n.changeLanguage('es');
    detailMock.mockReturnValue(successState(FULL_INCIDENT));
  });

  it('Params string → id y created=1 propagados', async () => {
    mockParams.current = { id: 'inc-uuid-1', created: '1' };
    await render(<TicketDetailRoute />);
    expect(screen.getByTestId('incident-created-banner')).toBeTruthy();
    expect(detailMock).toHaveBeenCalledWith('inc-uuid-1');
  });

  it('Params duplicados (array) → primer valor (defensivo)', async () => {
    mockParams.current = { id: ['primero', 'segundo'] };
    await render(<TicketDetailRoute />);
    expect(detailMock).toHaveBeenCalledWith('primero');
    expect(screen.queryByTestId('incident-created-banner')).toBeNull();
  });

  it('Sin param id → el hook degrada a 404 uniforme (se prueba en el hook)', async () => {
    mockParams.current = {};
    detailMock.mockReturnValue({
      status: 'error',
      data: null,
      error: new TicketingApiError({ code: 'IncidentNotFound', status: 404 }),
      refreshing: false,
      refetch: jest.fn(),
    });
    await render(<TicketDetailRoute />);
    expect(detailMock).toHaveBeenCalledWith('');
    expect(
      screen.getByText('La incidencia no existe o ya no está disponible.'),
    ).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incident-detail-return'));
    expect(mockRouter.back).toHaveBeenCalledTimes(1);
  });
});
