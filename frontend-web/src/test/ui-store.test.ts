import { describe, expect, it, vi } from 'vitest';
import i18n, {
  DEFAULT_LANGUAGE,
  isSupportedLanguage,
  SUPPORTED_LANGUAGES,
} from '../i18n';
import { useUiStore } from '../stores/ui-store';

/** T7.1/T7.3 — estado de UI (Zustand) sincronizado con i18next. */
describe('ui-store (idioma)', () => {
  it('arranca con el idioma por defecto (ES)', () => {
    expect(DEFAULT_LANGUAGE).toBe('es');
    expect(SUPPORTED_LANGUAGES).toEqual(['es', 'en']);
    expect(useUiStore.getState().language).toBe('es');
  });

  it('setLanguage actualiza el store y cambia i18next sin recarga', async () => {
    useUiStore.getState().setLanguage('en');
    expect(useUiStore.getState().language).toBe('en');
    await vi.waitFor(() => {
      expect(i18n.language).toBe('en');
    });
    expect(i18n.t('common.retry')).toBe('Retry');
  });

  it('isSupportedLanguage rechaza idiomas no soportados y undefined', () => {
    expect(isSupportedLanguage('es')).toBe(true);
    expect(isSupportedLanguage('en')).toBe(true);
    expect(isSupportedLanguage('fr')).toBe(false);
    expect(isSupportedLanguage(undefined)).toBe(false);
  });
});
