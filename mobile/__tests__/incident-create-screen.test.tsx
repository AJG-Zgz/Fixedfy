/**
 * Spec 006 T6 — pantalla de alta (`incident-create-screen.tsx`) con hooks
 * mockeados + ruta `app/tickets/new.tsx` (replace al detalle con `created:'1'`,
 * decisión de navegación ratificada de web T5). Casos: éxito, zod (sin
 * llamada), 422 en el selector, 403 QuotaExceeded en banner de cuota, 400 en
 * banner + campos, taxonomía cargando/errónea.
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react-native';
import React from 'react';

import { useActiveTaxonomy, useCreateIncident } from '@/features/ticketing/ticketing-queries';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import { IncidentCreateScreen } from '@/screens/incident-create-screen';
import NewTicketRoute from '../app/tickets/new';
import { i18n } from '@/i18n';

jest.mock('@/features/ticketing/ticketing-queries', () => ({
  useActiveTaxonomy: jest.fn(),
  useCreateIncident: jest.fn(),
}));

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn() };
jest.mock('expo-router', () => ({
  useRouter: () => mockRouter,
}));

jest.setTimeout(30000);

const taxonomyMock = useActiveTaxonomy as jest.MockedFunction<typeof useActiveTaxonomy>;
const createMock = useCreateIncident as jest.MockedFunction<typeof useCreateIncident>;

const submitFn = jest.fn();

function taxonomyOk() {
  return {
    status: 'success' as const,
    categories: [{ id: 'cat-1', name: 'Hardware' }],
    priorities: [{ id: 'pri-1', name: 'Media' }],
    error: null,
    refetch: jest.fn(),
  };
}

async function fillForm(title = 'Impresora atascada', description = 'No imprime desde ayer') {
  await fireEvent.changeText(screen.getByTestId('create-title'), title);
  await fireEvent.changeText(screen.getByTestId('create-description'), description);
  await fireEvent.press(screen.getByTestId('create-category-option-cat-1'));
  await fireEvent.press(screen.getByTestId('create-priority-option-pri-1'));
}

async function submit() {
  await fireEvent.press(screen.getByTestId('create-submit'));
}

describe('IncidentCreateScreen (spec 006 US-1)', () => {
  const originalLng = i18n.language;

  beforeEach(() => {
    jest.clearAllMocks();
    void i18n.changeLanguage('es');
    taxonomyMock.mockReturnValue(taxonomyOk());
    createMock.mockReturnValue({ submitting: false, submit: submitFn });
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('Valido → submit con input (id de selectores activos) → onCreated(id)', async () => {
    submitFn.mockResolvedValue({ incident: { id: 'id-9' }, incidentId: 'id-9' });
    const onCreated = jest.fn();
    await render(<IncidentCreateScreen onCreated={onCreated} />);
    await fillForm();
    await submit();
    await waitFor(() => {
      expect(submitFn).toHaveBeenCalledWith({
        title: 'Impresora atascada',
        description: 'No imprime desde ayer',
        categoryId: 'cat-1',
        priorityId: 'pri-1',
      });
    });
    await waitFor(() => {
      expect(onCreated).toHaveBeenCalledWith('id-9');
    });
  });

  it('TituloVacio → mensaje i18n, cero submit', async () => {
    await render(<IncidentCreateScreen />);
    await fillForm('', 'describe');
    await submit();
    expect(await screen.findByText('Introduce un título.')).toBeTruthy();
    expect(submitFn).not.toHaveBeenCalled();
  });

  it('Titulo151 → titleTooLong', async () => {
    await render(<IncidentCreateScreen />);
    await fillForm('x'.repeat(151), 'describe');
    await submit();
    expect(await screen.findByText('El título no puede superar los 150 caracteres.')).toBeTruthy();
    expect(submitFn).not.toHaveBeenCalled();
  });

  it('DescripcionTodoEspacios → descriptionRequired (VO sin trim, pero no vacío)', async () => {
    await render(<IncidentCreateScreen />);
    await fillForm('titulo', '   ');
    await submit();
    expect(await screen.findByText('Introduce una descripción.')).toBeTruthy();
    expect(submitFn).not.toHaveBeenCalled();
  });

  it('SinSelectores → validación en cada selector, cero submit', async () => {
    await render(<IncidentCreateScreen />);
    await fireEvent.changeText(screen.getByTestId('create-title'), 'titulo');
    await fireEvent.changeText(screen.getByTestId('create-description'), 'descripcion');
    await submit();
    expect(await screen.findByText('Selecciona una categoría.')).toBeTruthy();
    expect(screen.getByText('Selecciona una prioridad.')).toBeTruthy();
    expect(submitFn).not.toHaveBeenCalled();
  });

  it('422InvalidCategory → error SOLO en el selector de categoría (D6, sin oráculo)', async () => {
    submitFn.mockRejectedValue(new TicketingApiError({ code: 'InvalidCategory', status: 422 }));
    await render(<IncidentCreateScreen />);
    await fillForm();
    await submit();
    await screen.findByTestId('create-category-error');
    expect(
      await screen.findByText('La categoría seleccionada ya no está disponible. Elige otra.'),
    ).toBeTruthy();
    expect(screen.queryByTestId('create-priority-error')).toBeNull();
    // Sin banner duplicado (paridad web T5: el 422 vive EN el selector).
    expect(screen.queryByTestId('create-error')).toBeNull();
  });

  it('403QuotaExceeded → banner de cuota (warning, no danger)', async () => {
    submitFn.mockRejectedValue(new TicketingApiError({ code: 'QuotaExceeded', status: 403 }));
    await render(<IncidentCreateScreen />);
    await fillForm();
    await submit();
    const banner = await screen.findByTestId('create-quota-banner');
    expect(
      within(banner).getByText(
        'Tu organización ha superado la cuota de incidencias. Contacta con el administrador.',
      ),
    ).toBeTruthy();
    expect(screen.queryByTestId('create-error')).toBeNull();
  });

  it('403Forbidden → banner genérico de permiso', async () => {
    submitFn.mockRejectedValue(new TicketingApiError({ code: 'Forbidden', status: 403 }));
    await render(<IncidentCreateScreen />);
    await fillForm();
    await submit();
    expect(await screen.findByText('No tienes permiso para ver o crear incidencias.')).toBeTruthy();
    expect(screen.queryByTestId('create-quota-banner')).toBeNull();
  });

  it('400ValidationFailed → banner i18n sin texto crudo del servidor', async () => {
    submitFn.mockRejectedValue(
      new TicketingApiError({
        code: 'ValidationFailed',
        status: 400,
        fieldErrors: { Title: ['obligatorio para el usuario Pepito'] },
      }),
    );
    const tree = await render(<IncidentCreateScreen />);
    await fillForm();
    await submit();
    const banner = await screen.findByTestId('create-error');
    expect(within(banner).getByText('Revisa los datos del formulario e inténtalo de nuevo.')).toBeTruthy();
    // El árbol renderizado completo no contiene valores del ProblemDetails (PII).
    const serialized = JSON.stringify(tree.toJSON());
    expect(serialized).not.toContain('Pepito');
    expect(serialized).not.toContain('obligatorio para el usuario');
  });

  it('TaxonomiaCargando → submit deshabilitado', async () => {
    taxonomyMock.mockReturnValue({
      status: 'loading',
      categories: [],
      priorities: [],
      error: null,
      refetch: jest.fn(),
    });
    await render(<IncidentCreateScreen />);
    expect(screen.getAllByTestId('create-taxonomy-loading').length).toBeGreaterThan(0);
    expect(screen.getByTestId('create-submit').props.accessibilityState).toEqual({
      disabled: true,
      busy: false,
    });
  });

  it('TaxonomiaError → banner + retry llama refetch', async () => {
    const refetch = jest.fn();
    taxonomyMock.mockReturnValue({
      status: 'error',
      categories: [],
      priorities: [],
      error: new TicketingApiError({ code: 'NetworkError', status: 0 }),
      refetch,
    });
    await render(<IncidentCreateScreen />);
    expect(await screen.findByText('No se pudo conectar con el servidor. Comprueba tu conexión.')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('create-taxonomy-retry'));
    expect(refetch).toHaveBeenCalledTimes(1);
  });

  it('Cancel → onCancel', async () => {
    const onCancel = jest.fn();
    await render(<IncidentCreateScreen onCancel={onCancel} />);
    await fireEvent.press(screen.getByTestId('create-cancel'));
    expect(onCancel).toHaveBeenCalledTimes(1);
  });
});

describe('Ruta /tickets/new — navegación post-creación', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    taxonomyMock.mockReturnValue(taxonomyOk());
    createMock.mockReturnValue({ submitting: false, submit: submitFn });
  });

  it('201 con id → replace al detalle con created:1 (modal fuera del back-stack)', async () => {
    submitFn.mockResolvedValue({ incident: { id: 'id-9' }, incidentId: 'id-9' });
    await render(<NewTicketRoute />);
    await fillForm();
    await submit();
    await waitFor(() => {
      expect(mockRouter.replace).toHaveBeenCalledWith({
        pathname: '/tickets/[id]',
        params: { id: 'id-9', created: '1' },
      });
    });
  });

  it('201 sin id resoluble → back a la lista (ya invalidada)', async () => {
    submitFn.mockResolvedValue({ incident: {}, incidentId: '' });
    await render(<NewTicketRoute />);
    await fillForm();
    await submit();
    await waitFor(() => {
      expect(mockRouter.back).toHaveBeenCalledTimes(1);
    });
    expect(mockRouter.replace).not.toHaveBeenCalled();
  });
});
