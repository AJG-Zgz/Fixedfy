import { getLocales } from 'expo-localization';
import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';

import en from './locales/en.json';
import es from './locales/es.json';

/**
 * Idiomas soportados (spec 001 §7 / AGENTS.md §8). ES es el idioma por defecto:
 * si el dispositivo no reporta `en`, caemos en español.
 */
export const SUPPORTED_LANGUAGES = ['es', 'en'] as const;
export type SupportedLanguage = (typeof SUPPORTED_LANGUAGES)[number];

export const DEFAULT_LANGUAGE: SupportedLanguage = 'es';

export const RESOURCES: Record<SupportedLanguage, object> = { es, en };

/**
 * Determina el idioma inicial a partir de las etiquetas BCP-47 de
 * `expo-localization` (p. ej. `es-MX`, `en-US`, `en-GB`). Se expone como
 * función pura sobre un array inyectable para poder testearla sin el módulo nativo.
 */
export function detectInitialLanguage(
  languageTags: readonly string[] = getLocales().map((locale) => locale.languageTag),
): SupportedLanguage {
  for (const tag of languageTags) {
    const base = tag.split('-')[0]?.toLowerCase();
    if (base === 'en') {
      return 'en';
    }
    if (base === 'es') {
      return 'es';
    }
  }
  return DEFAULT_LANGUAGE;
}

/**
 * Inicializa i18next (patrón idéntico al web: recursos empaquetados,
 * inicialización síncrona, sin backend provider en 001).
 * Es idempotente: `expo-router` puede re-montar el layout raíz.
 */
export function setupI18n(languages?: readonly string[]): typeof i18n {
  if (!i18n.isInitialized) {
    const lng = detectInitialLanguage(languages);
    // eslint-disable-next-line import/no-named-as-default-member -- `.use` es la API de encadenamiento del singleton
    void i18n.use(initReactI18next).init({
      lng,
      fallbackLng: DEFAULT_LANGUAGE,
      resources: {
        es: { translation: RESOURCES.es },
        en: { translation: RESOURCES.en },
      },
      interpolation: { escapeValue: false }, // React Native ya escapa el render
    });
  }
  return i18n;
}

// Inicialización en carga de módulo: el layout raíz y los tests comparten instancia.
setupI18n();

export { i18n };
