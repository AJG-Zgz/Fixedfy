import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import en from './locales/en.json';
import es from './locales/es.json';

/**
 * Idiomas soportados (ES por defecto, EN completo — AGENTS.md §5/§8, spec 001 §7).
 * Exportación de constantes permitida para react-refresh (solo constantes).
 */
export const SUPPORTED_LANGUAGES = ['es', 'en'] as const;

export type SupportedLanguage = (typeof SUPPORTED_LANGUAGES)[number];

export const DEFAULT_LANGUAGE: SupportedLanguage = 'es';

/** Guardia de tipo para valores de idioma provenientes del exterior. */
export function isSupportedLanguage(value: string | undefined): value is SupportedLanguage {
  return value !== undefined && (SUPPORTED_LANGUAGES as readonly string[]).includes(value);
}

// Inicialización idempotente: el módulo puede importarse desde main.tsx,
// stores o tests sin duplicar el init (i18next es singleton).
if (!i18n.isInitialized) {
  void i18n.use(initReactI18next).init({
    resources: {
      es: { translation: es },
      en: { translation: en },
    },
    lng: DEFAULT_LANGUAGE,
    fallbackLng: DEFAULT_LANGUAGE,
    supportedLngs: [...SUPPORTED_LANGUAGES],
    // React ya escapa el texto renderizado; no doble escapado.
    interpolation: { escapeValue: false },
  });
}

export default i18n;
