import { create } from 'zustand';
import i18n, { DEFAULT_LANGUAGE, isSupportedLanguage, type SupportedLanguage } from '../i18n';

/**
 * Estado de UI con Zustand (AGENTS.md §5). El idioma de UI vive aquí y se
 * sincroniza con i18next; el negocio (estado de servidor) irá en React Query.
 */
export interface UiState {
  readonly language: SupportedLanguage;
  setLanguage: (language: SupportedLanguage) => void;
}

function currentLanguage(): SupportedLanguage {
  const resolved = i18n.resolvedLanguage ?? i18n.language;
  return isSupportedLanguage(resolved) ? resolved : DEFAULT_LANGUAGE;
}

export const useUiStore = create<UiState>()((set) => ({
  language: currentLanguage(),
  setLanguage: (language) => {
    // changeLanguage re-renderiza los componentes con useTranslation sin
    // recargar la página (requisito T7.3); devuelve Promise que no bloquea.
    void i18n.changeLanguage(language);
    set({ language });
  },
}));
