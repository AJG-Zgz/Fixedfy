/**
 * Spec 006 T6 — claves de etiqueta de estado (`incident-status.ts`) y validación
 * zod del formulario (`incident-form.ts`): los mensajes son CLAVES i18n (no
 * texto); `IncidentTitle` 1..150 trim; `IncidentDescription` 1..10.000 SIN trim
 * (Markdown, D2) aunque «todo espacios» cuenta como vacío. Espejo de las reglas
 * de Domain/Application (autoridad real: el backend).
 */
import {
  createIncidentSchema,
  INCIDENT_DESCRIPTION_MAX_LENGTH,
  INCIDENT_TITLE_MAX_LENGTH,
  incidentDescriptionField,
  incidentTitleField,
} from '@/features/ticketing/incident-form';
import {
  incidentStatusLabelKey,
  INCIDENT_STATUSES,
} from '@/features/ticketing/incident-status';

describe('incident-status: clave i18n del chip', () => {
  it('Open (literal del VO, desviación ratificada T4) → incident.status.Open', () => {
    expect(INCIDENT_STATUSES).toEqual(['Open', 'InProgress', 'Resolved', 'Closed']);
    expect(incidentStatusLabelKey('Open')).toBe('incident.status.Open');
    expect(incidentStatusLabelKey(' open ')).toBe('incident.status.unknown');
  });

  it.each([
    ['InProgress', 'incident.status.InProgress'],
    ['Resolved', 'incident.status.Resolved'],
    ['Closed', 'incident.status.Closed'],
  ] as const)('spec 007: estado del VO %p → %p (chip extendido)', (status, expected) => {
    expect(incidentStatusLabelKey(status)).toBe(expected);
  });

  it.each([undefined, null, '', 'Reopened', 'in-progress'])(
    'valor %p sin traducción → incident.status.unknown (nunca literal crudo)',
    (status) => {
      expect(incidentStatusLabelKey(status)).toBe('incident.status.unknown');
    },
  );
});

describe('incident-form: límites del contrato', () => {
  it('constantes = reglas de Domain (150 / 10.000)', () => {
    expect(INCIDENT_TITLE_MAX_LENGTH).toBe(150);
    expect(INCIDENT_DESCRIPTION_MAX_LENGTH).toBe(10_000);
  });
});

describe('incident-form: título (1..150, trim)', () => {
  it('Valido_trim: recorta y pasa', () => {
    const result = incidentTitleField.safeParse('  impresora atascada  ');
    expect(result.success).toBe(true);
    expect(result.success && result.data).toBe('impresora atascada');
  });

  it.each(['', '   ', '\t\n'] as const)('Vacío/todo espacios %p → titleRequired', (value) => {
    const result = incidentTitleField.safeParse(value);
    expect(result.success).toBe(false);
    expect(result.error?.issues[0]?.message).toBe('incident.validation.titleRequired');
  });

  it('151 caracteres → titleTooLong (clave i18n, no texto)', () => {
    const result = incidentTitleField.safeParse('x'.repeat(151));
    expect(result.success).toBe(false);
    expect(result.error?.issues[0]?.message).toBe('incident.validation.titleTooLong');
  });

  it('150 caracteres justos → válido', () => {
    expect(incidentTitleField.safeParse('x'.repeat(150)).success).toBe(true);
  });
});

describe('incident-form: descripción (1..10.000, SIN trim — D2)', () => {
  it('ConservaEspaciosSignificativos_del Markdown', () => {
    const raw = '  línea con sangrado\n\n**negrita** final  ';
    const result = incidentDescriptionField.safeParse(raw);
    expect(result.success).toBe(true);
    expect(result.success && result.data).toBe(raw);
  });

  it.each(['', '   ', '\n\n\t'] as const)('Vacío/todo espacios %p → descriptionRequired', (value) => {
    const result = incidentDescriptionField.safeParse(value);
    expect(result.success).toBe(false);
    expect(result.error?.issues[0]?.message).toBe('incident.validation.descriptionRequired');
  });

  it('10.001 caracteres → descriptionTooLong; 10.000 justos → válido', () => {
    expect(incidentDescriptionField.safeParse('x'.repeat(10_001)).success).toBe(false);
    expect(incidentDescriptionField.safeParse('x'.repeat(10_000)).success).toBe(true);
  });
});

describe('incident-form: schema combinado', () => {
  it('Valido_ambosCampos', () => {
    const result = createIncidentSchema.safeParse({
      title: ' Impresora atascada ',
      description: '# Markdown\n  con sangrado',
    });
    expect(result.success).toBe(true);
    expect(result.success && result.data.title).toBe('Impresora atascada');
    expect(result.success && result.data.description).toBe('# Markdown\n  con sangrado');
  });

  it('ReportaPrimero_FallaTítulo', () => {
    const result = createIncidentSchema.safeParse({ title: '', description: '' });
    expect(result.success).toBe(false);
    const messages = (result.error?.issues ?? []).map((issue) => issue.message);
    expect(messages).toContain('incident.validation.titleRequired');
    expect(messages).toContain('incident.validation.descriptionRequired');
  });
});
